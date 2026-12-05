using System.Text.Json;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Application.Notifications;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JobHunter.Tests;

public class DiscoverySettingsTests
{
    [Fact]
    public void Greenhouse_runs_often_and_everything_else_hourly_by_default()
    {
        var s = new DiscoverySettings().Validated();
        Assert.Equal(TimeSpan.FromMinutes(5), s.IntervalFor("Greenhouse"));
        Assert.Equal(TimeSpan.FromMinutes(5), s.IntervalFor("greenhouse"));            // case does not matter
        Assert.Equal(TimeSpan.FromMinutes(60), s.IntervalFor("Tavily"));
    }

    [Fact]
    public void Values_are_clamped_and_overrides_work()
    {
        var s = new DiscoverySettings
        {
            DefaultIntervalMinutes = 99999, FailedRetryMinutes = -3, LogRetentionDays = 0,
            SourceIntervals = new(StringComparer.OrdinalIgnoreCase) { ["Jooble"] = 15, ["Adzuna"] = -9 }
        }.Validated();
        Assert.Equal(1440, s.DefaultIntervalMinutes);
        Assert.Equal(0, s.FailedRetryMinutes);
        Assert.Equal(1, s.LogRetentionDays);
        Assert.Equal(TimeSpan.FromMinutes(15), s.IntervalFor("Jooble"));
        Assert.Equal(TimeSpan.Zero, s.IntervalFor("Adzuna"));                         // 0 = search every cycle
    }
}

public class DiscoveryThrottleAndLogTests
{
    private class Source(string name, Func<JobSearchCriteria, IReadOnlyList<JobDto>>? behavior = null) : IJobSource
    {
        public int Calls;
        public string Name => name;
        public Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria c, CancellationToken ct = default)
        {
            Calls++;
            // By default: one job per search, named after the search, so different searches find different jobs.
            return Task.FromResult(behavior?.Invoke(c) ??
                (IReadOnlyList<JobDto>)new[] { new JobDto { Source = name, ExternalId = "j-" + string.Join("-", c.Titles), Title = c.Titles.FirstOrDefault() ?? "x" } });
        }
        public Task<JobDto?> GetDetailsAsync(string id, CancellationToken ct = default) => Task.FromResult<JobDto?>(null);
    }

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static JobDiscoveryService Svc(AppDbContext db, params IJobSource[] sources) =>
        new(db, sources, new JobIngestionService(db, NullLogger<JobIngestionService>.Instance), NullLogger<JobDiscoveryService>.Instance);

    private static async Task<AppDbContext> DbWithProfiles(params (string User, string Title)[] profiles)
    {
        var db = NewDb();
        foreach (var (u, t) in profiles) db.UserJobPreferences.Add(new UserJobPreference { UserId = u, JobTitle = t, IsActive = true });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task Backdate(AppDbContext db, TimeSpan by)
    {
        foreach (var l in await db.SearchExecutionLogs.ToListAsync()) l.StartedAt = DateTime.UtcNow - by;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_same_search_is_not_repeated_before_its_interval_has_passed()
    {
        var db = await DbWithProfiles(("u1", "Backend"));
        var src = new Source("Adzuna");
        var svc = Svc(db, src);

        await svc.DiscoverAsync();
        var second = await svc.DiscoverAsync();

        Assert.Equal(1, src.Calls);
        Assert.Equal(1, second.Skipped);

        await Backdate(db, TimeSpan.FromMinutes(61));
        await svc.DiscoverAsync();
        Assert.Equal(2, src.Calls);                                              // due again after an hour
    }

    [Fact]
    public async Task A_source_with_a_short_interval_runs_again_sooner()
    {
        var db = await DbWithProfiles(("u1", "Backend"));
        var src = new Source("Greenhouse");
        var svc = Svc(db, src);
        await svc.DiscoverAsync();
        await Backdate(db, TimeSpan.FromMinutes(6));
        await svc.DiscoverAsync();
        Assert.Equal(2, src.Calls);                                              // 5-minute interval, 6 minutes passed
    }

    [Fact]
    public async Task Users_with_the_same_search_share_one_run_and_both_get_the_jobs()
    {
        var db = await DbWithProfiles(("u1", "Backend"), ("u2", "Backend"), ("u3", "Designer"));
        var src = new Source("Adzuna");

        await Svc(db, src).DiscoverAsync();

        Assert.Equal(2, src.Calls);                                              // "Backend" once, "Designer" once
        var backendJob = (await db.Jobs.SingleAsync(j => j.Title == "Backend")).Id;
        var designerJob = (await db.Jobs.SingleAsync(j => j.Title == "Designer")).Id;
        var leads = await db.UserJobLeads.ToListAsync();
        Assert.Equal(new[] { "u1", "u2" }, leads.Where(l => l.JobId == backendJob).Select(l => l.UserId).OrderBy(x => x));
        Assert.Equal(new[] { "u3" }, leads.Where(l => l.JobId == designerJob).Select(l => l.UserId));
        Assert.All(leads, l => Assert.Equal("Search", l.Origin));
    }

    [Fact]
    public async Task Every_search_is_logged_with_counts_and_timing()
    {
        var db = await DbWithProfiles(("u1", "Backend"));
        await Svc(db, new Source("Adzuna")).DiscoverAsync();

        var log = await db.SearchExecutionLogs.SingleAsync();
        Assert.Equal("Adzuna", log.SourceKey);
        Assert.Equal(SearchStatus.Success, log.Status);
        Assert.Equal(1, log.ResultCount);
        Assert.Equal(1, log.NewJobCount);
        Assert.True(log.DurationMs >= 0);
        Assert.Contains("titles=Backend", log.Query);
        Assert.Equal("u1", log.UserId);                                          // a single user's search is attributed to them
        Assert.Null(log.Error);
    }

    [Fact]
    public async Task A_shared_search_is_not_attributed_to_one_user()
    {
        var db = await DbWithProfiles(("u1", "Backend"), ("u2", "Backend"));
        await Svc(db, new Source("Adzuna")).DiscoverAsync();
        Assert.Null((await db.SearchExecutionLogs.SingleAsync()).UserId);
    }

    [Fact]
    public async Task A_failure_is_logged_and_retried_sooner_than_a_success()
    {
        var db = await DbWithProfiles(("u1", "Backend"));
        var failing = new Source("Adzuna", _ => throw new HttpRequestException("down: https://x.test/?key=SECRET"));
        var svc = Svc(db, failing);

        var first = await svc.DiscoverAsync();
        Assert.Equal(1, first.FailedSources);
        var log = await db.SearchExecutionLogs.SingleAsync();
        Assert.Equal(SearchStatus.Failed, log.Status);
        Assert.StartsWith("HttpRequestException", log.Error);
        Assert.True(log.Error!.Length <= 500);
        Assert.DoesNotContain("SECRET", log.Error);                              // keys never reach the log table
        Assert.DoesNotContain("x.test", log.Error);

        await svc.DiscoverAsync();
        Assert.Equal(1, failing.Calls);                                          // too soon to retry

        await Backdate(db, TimeSpan.FromMinutes(11));                            // past the 10-minute retry, well inside the hour
        await svc.DiscoverAsync();
        Assert.Equal(2, failing.Calls);
    }

    [Fact]
    public async Task One_failing_source_does_not_stop_the_others_and_status_rows_follow_the_outcome()
    {
        var db = await DbWithProfiles(("u1", "Backend"));
        db.JobSources.Add(new JobSource { Key = "Bad", DisplayName = "Bad" });
        db.JobSources.Add(new JobSource { Key = "Good", DisplayName = "Good" });
        await db.SaveChangesAsync();
        var good = new Source("Good");
        var bad = new Source("Bad", _ => throw new InvalidOperationException("boom"));

        var s = await Svc(db, bad, good).DiscoverAsync();

        Assert.Equal(1, s.Stored);
        var rows = await db.JobSources.ToDictionaryAsync(r => r.Key);
        Assert.NotNull(rows["Good"].LastSuccessAt);
        Assert.Null(rows["Good"].LastError);
        Assert.Equal(0, rows["Good"].ConsecutiveFailures);
        Assert.Equal(1, rows["Bad"].ConsecutiveFailures);
        Assert.Equal("InvalidOperationException", rows["Bad"].LastError);
        Assert.NotNull(rows["Bad"].LastRunAt);
        Assert.Null(rows["Bad"].LastSuccessAt);
    }

    [Fact]
    public async Task Old_search_logs_are_purged_and_recent_ones_kept()
    {
        var db = await DbWithProfiles(("u1", "Backend"));
        db.SearchExecutionLogs.Add(new SearchExecutionLog { SourceKey = "X", StartedAt = DateTime.UtcNow.AddDays(-40) });
        db.SearchExecutionLogs.Add(new SearchExecutionLog { SourceKey = "Y", StartedAt = DateTime.UtcNow.AddDays(-5) });
        await db.SaveChangesAsync();

        await Svc(db).DiscoverAsync();

        Assert.Equal(new[] { "Y" }, await db.SearchExecutionLogs.Select(l => l.SourceKey).ToListAsync());
    }

    [Fact]
    public async Task Last_seen_is_refreshed_at_most_once_an_hour()
    {
        using var db = NewDb();
        var ingestion = new JobIngestionService(db, NullLogger<JobIngestionService>.Instance);
        var job = new JobDto { Source = "S", ExternalId = "1", Title = "Dev" };
        await ingestion.IngestAsync(new[] { job });

        var row = await db.Jobs.SingleAsync();
        row.LastSeenAt = DateTime.UtcNow.AddHours(-3);
        await db.SaveChangesAsync();
        await ingestion.IngestAsync(new[] { job });
        Assert.True((DateTime.UtcNow - (await db.Jobs.SingleAsync()).LastSeenAt!.Value).TotalMinutes < 5);   // seen again: refreshed

        var tenMinutesAgo = DateTime.UtcNow.AddMinutes(-10);
        (await db.Jobs.SingleAsync()).LastSeenAt = tenMinutesAgo;
        await db.SaveChangesAsync();
        await ingestion.IngestAsync(new[] { job });
        Assert.Equal(tenMinutesAgo, (await db.Jobs.SingleAsync()).LastSeenAt);                                // too recent: untouched
        Assert.Equal(1, await db.Jobs.CountAsync());                                                          // and still no duplicate
    }
}

public class NotificationTests
{
    private class ByTitleMatcher : IJobMatchingService
    {
        public Task<MatchOutcome> MatchAsync(CvData cv, JobDto job, UserJobPreference? p, CancellationToken ct = default)
        {
            var score = job.Title.Contains("High") ? 85 : 70;
            return Task.FromResult(new MatchOutcome(score, new string[0], new string[0], "e", "l", "x",
                new MatchDetails(score, score, score, score, score, false, null) { ScoringVersion = 2 }));
        }
    }

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static string CvJson() => JsonSerializer.Serialize(new CvData { ProgrammingLanguages = { "C#" } }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static async Task<AppDbContext> Seed(string user, int threshold, params string[] jobTitles)
    {
        var db = NewDb();
        db.UserCVs.Add(new UserCV { UserId = user, FileName = "a.pdf", FilePath = "p", FileType = "pdf", IsActive = true, Profile = new CVProfile { ExtractedDataJson = CvJson() } });
        db.UserJobPreferences.Add(new UserJobPreference { UserId = user, JobTitle = "Dev", MinimumMatchScore = threshold, IsActive = true });
        foreach (var (t, i) in jobTitles.Select((t, i) => (t, i)))
            db.Jobs.Add(new Job { Source = "S", ExternalId = $"{i}", Title = t, ContentHash = $"h{i}" });
        await db.SaveChangesAsync();
        return db;
    }

    private static MatchRunService Run(AppDbContext db) => new(db, new ByTitleMatcher(), NullLogger<MatchRunService>.Instance);

    [Fact]
    public async Task Only_matches_that_reach_the_profiles_minimum_score_notify()
    {
        var db = await Seed("u1", 80, "Dev High", "Dev Low");
        await Run(db).RunAsync();

        var n = await db.Notifications.SingleAsync();
        Assert.Equal("u1", n.UserId);
        Assert.Equal(NotificationType.MatchThreshold, n.Type);
        Assert.Contains("85%", n.Title);
        Assert.Contains("Dev High", n.Title);
        Assert.False(n.IsRead);
        var match = await db.JobMatchResults.SingleAsync(r => r.JobId == n.JobId);
        Assert.Equal(match.Id, n.MatchResultId);                                 // links to the match page
    }

    [Fact]
    public async Task A_lower_threshold_notifies_for_more_jobs()
    {
        var db = await Seed("u1", 60, "Dev High", "Dev Low");
        await Run(db).RunAsync();
        Assert.Equal(2, await db.Notifications.CountAsync());
    }

    [Fact]
    public async Task Running_again_never_notifies_twice_for_the_same_job()
    {
        var db = await Seed("u1", 80, "Dev High");
        var svc = Run(db);
        await svc.RunAsync();
        await svc.RunAsync();
        Assert.Equal(1, await db.Notifications.CountAsync());
    }

    [Fact]
    public async Task An_existing_notification_for_the_job_is_not_duplicated()
    {
        var db = await Seed("u1", 80, "Dev High");
        var jobId = (await db.Jobs.SingleAsync()).Id;
        db.Notifications.Add(new Notification { UserId = "u1", JobId = jobId, Type = NotificationType.MatchThreshold, Title = "already" });
        await db.SaveChangesAsync();

        await Run(db).RunAsync();

        Assert.Equal("already", (await db.Notifications.SingleAsync()).Title);
    }

    [Fact]
    public async Task One_run_sends_a_few_notifications_and_a_summary_instead_of_flooding()
    {
        var db = await Seed("u1", 80, Enumerable.Range(0, 13).Select(i => $"Dev High {i}").ToArray());
        await Run(db).RunAsync();

        var all = await db.Notifications.ToListAsync();
        Assert.Equal(MatchRunService.MaxNotificationsPerUserPerRun, all.Count(n => n.Type == NotificationType.MatchThreshold));
        var summary = Assert.Single(all, n => n.Type == NotificationType.System);
        Assert.Contains("3 more", summary.Title);
        Assert.Null(summary.JobId);
    }

    [Fact]
    public async Task Rescoring_an_old_result_does_not_notify()
    {
        var db = await Seed("u1", 80, "Dev High");
        var job = await db.Jobs.SingleAsync();
        job.DiscoveredAt = DateTime.UtcNow.AddDays(-60);                         // too old to be new: only rescoring touches it
        db.JobMatchResults.Add(new JobMatchResult
        {
            UserId = "u1", JobId = job.Id, CVProfileId = (await db.CVProfiles.SingleAsync()).Id, MatchScore = 11,
            MatchingSkillsJson = "[]", MissingSkillsJson = "[]", DetailsJson = """{"scores":{"technical":1},"experienceCompatibility":"e","locationCompatibility":"l","preferenceId":1}"""
        });
        await db.SaveChangesAsync();

        var run = await Run(db).RunAsync();

        Assert.Equal(1, run.Rescored);
        Assert.Equal(85, (await db.JobMatchResults.SingleAsync()).MatchScore);
        Assert.Empty(db.Notifications);
    }

    [Fact]
    public async Task Users_without_a_match_get_nothing()
    {
        var db = await Seed("u1", 80, "Dev High");
        db.UserCVs.Add(new UserCV { UserId = "u2", FileName = "b.pdf", FilePath = "p", FileType = "pdf", IsActive = true, Profile = new CVProfile { ExtractedDataJson = CvJson() } });
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u2", JobTitle = "Designer", IsActive = true });
        await db.SaveChangesAsync();

        await Run(db).RunAsync();

        Assert.Equal(new[] { "u1" }, await db.Notifications.Select(n => n.UserId).Distinct().ToListAsync());
    }

    // ---------------- the service the pages use ----------------

    [Fact]
    public async Task Counts_lists_and_clears_only_the_users_own_notifications()
    {
        using var db = NewDb();
        db.Notifications.AddRange(
            new Notification { UserId = "u1", Type = NotificationType.System, Title = "old read", IsRead = true, CreatedAt = DateTime.UtcNow.AddDays(-2) },
            new Notification { UserId = "u1", Type = NotificationType.System, Title = "unread A", CreatedAt = DateTime.UtcNow.AddHours(-2) },
            new Notification { UserId = "u1", Type = NotificationType.System, Title = "unread B", CreatedAt = DateTime.UtcNow.AddHours(-1) },
            new Notification { UserId = "u2", Type = NotificationType.System, Title = "someone else's" });
        await db.SaveChangesAsync();
        var svc = new NotificationService(db);

        Assert.Equal(2, await svc.UnreadCountAsync("u1"));
        Assert.Equal(new[] { "unread B", "unread A", "old read" }, (await svc.ListAsync("u1")).Select(n => n.Title));   // unread first, newest first

        var theirs = (await db.Notifications.SingleAsync(n => n.UserId == "u2")).Id;
        Assert.Null(await svc.MarkReadAsync("u1", theirs));                      // cannot touch another user's
        Assert.Equal(1, await svc.UnreadCountAsync("u2"));

        Assert.Equal(2, await svc.MarkAllReadAsync("u1"));
        Assert.Equal(0, await svc.UnreadCountAsync("u1"));
        Assert.Equal(1, await svc.UnreadCountAsync("u2"));                       // other users untouched
    }
}

public class ErrorRedactionTests
{
    [Theory]
    [InlineData("failed https://api.x.test/v1?app_key=ABC123&q=1", "ABC123")]
    [InlineData("bad Authorization: Bearer tvly-SECRET", "tvly-SECRET")]
    [InlineData("password=hunter2 rejected", "hunter2")]
    [InlineData("call to http://jooble.org/api/0123456789abcdef failed", "0123456789abcdef")]
    public void Secrets_and_links_are_removed_from_stored_errors(string message, string secret) =>
        Assert.DoesNotContain(secret, JobDiscoveryService.Redact(message));

    [Fact]
    public void Ordinary_text_is_kept() =>
        Assert.Equal("The request timed out after 20 seconds", JobDiscoveryService.Redact("The request timed out after 20 seconds"));
}
