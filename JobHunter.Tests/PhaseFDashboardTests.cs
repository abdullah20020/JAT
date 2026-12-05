using JobHunter.Application.Dashboard;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace JobHunter.Tests;

/// <summary>Saved / dismissed: uses SQLite so the unique row per user and job is really enforced.</summary>
public class JobStateServiceTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;
    private readonly JobStateService _svc;
    private int _jobId;

    public JobStateServiceTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(new ApplicationUser { Id = "u1", UserName = "a@t.dev", Email = "a@t.dev" }, new ApplicationUser { Id = "u2", UserName = "b@t.dev", Email = "b@t.dev" });
        var job = new Job { Source = "S", ExternalId = "1", Title = "Dev", ContentHash = "h" };
        _db.Jobs.Add(job);
        _db.SaveChanges();
        _jobId = job.Id;
        _svc = new JobStateService(_db);
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private async Task<(bool Saved, bool Dismissed)?> State(string user)
    {
        _db.ChangeTracker.Clear();
        var s = await _db.UserJobStates.SingleOrDefaultAsync(x => x.UserId == user && x.JobId == _jobId);
        return s is null ? null : (s.IsSaved, s.IsDismissed);
    }

    [Fact]
    public async Task Save_and_dismiss_replace_each_other()
    {
        await _svc.SetAsync("u1", _jobId, JobStateAction.Save);
        Assert.Equal((true, false), await State("u1"));

        await _svc.SetAsync("u1", _jobId, JobStateAction.Dismiss);
        Assert.Equal((false, true), await State("u1"));                      // dismissing a saved job unsaves it

        await _svc.SetAsync("u1", _jobId, JobStateAction.Save);
        Assert.Equal((true, false), await State("u1"));                      // saving a dismissed job restores it
    }

    [Fact]
    public async Task Undoing_everything_leaves_no_row()
    {
        await _svc.SetAsync("u1", _jobId, JobStateAction.Save);
        await _svc.SetAsync("u1", _jobId, JobStateAction.Unsave);
        Assert.Null(await State("u1"));

        await _svc.SetAsync("u1", _jobId, JobStateAction.Dismiss);
        await _svc.SetAsync("u1", _jobId, JobStateAction.Restore);
        Assert.Null(await State("u1"));
    }

    [Fact]
    public async Task Undoing_something_that_was_never_set_is_harmless()
    {
        Assert.True(await _svc.SetAsync("u1", _jobId, JobStateAction.Unsave));
        Assert.True(await _svc.SetAsync("u1", _jobId, JobStateAction.Restore));
        Assert.Null(await State("u1"));
    }

    [Fact]
    public async Task Repeating_an_action_keeps_a_single_row()
    {
        await _svc.SetAsync("u1", _jobId, JobStateAction.Save);
        await _svc.SetAsync("u1", _jobId, JobStateAction.Save);
        Assert.Equal(1, await _db.UserJobStates.CountAsync());
    }

    [Fact]
    public async Task One_users_choice_never_touches_another_users()
    {
        await _svc.SetAsync("u1", _jobId, JobStateAction.Dismiss);
        await _svc.SetAsync("u2", _jobId, JobStateAction.Save);
        Assert.Equal((false, true), await State("u1"));
        Assert.Equal((true, false), await State("u2"));
    }

    [Fact]
    public async Task An_unknown_job_is_refused() =>
        Assert.False(await _svc.SetAsync("u1", 999999, JobStateAction.Save));
}

public class StateFiltersTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // Three jobs for user "u": one saved, one dismissed, one untouched. User "other" dismissed the untouched one.
    private static async Task<(AppDbContext Db, Job Saved, Job Dismissed, Job Plain)> Seed()
    {
        var db = NewDb();
        Job J(string t, string id) => new() { Source = "S", ExternalId = id, Title = t, ContentHash = id, DiscoveredAt = DateTime.UtcNow };
        var saved = J("Saved job", "1"); var dismissed = J("Dismissed job", "2"); var plain = J("Plain job", "3");
        db.Jobs.AddRange(saved, dismissed, plain);
        await db.SaveChangesAsync();
        db.UserJobStates.AddRange(
            new UserJobState { UserId = "u", JobId = saved.Id, IsSaved = true },
            new UserJobState { UserId = "u", JobId = dismissed.Id, IsDismissed = true },
            new UserJobState { UserId = "other", JobId = plain.Id, IsDismissed = true });
        db.JobMatchResults.AddRange(
            new JobMatchResult { UserId = "u", JobId = saved.Id, CVProfileId = 1, MatchScore = 90 },
            new JobMatchResult { UserId = "u", JobId = dismissed.Id, CVProfileId = 1, MatchScore = 95 },
            new JobMatchResult { UserId = "u", JobId = plain.Id, CVProfileId = 1, MatchScore = 70 });
        await db.SaveChangesAsync();
        return (db, saved, dismissed, plain);
    }

    private static string[] Titles(PagedResult<UserJobItem> r) => r.Items.Select(i => i.Job.Title).OrderBy(t => t).ToArray();

    [Fact]
    public async Task Jobs_hide_dismissed_by_default()
    {
        var (db, _, _, _) = await Seed();
        var r = await new JobQueryService(db).ListForUserAsync("u", new UserJobFilter());
        Assert.Equal(new[] { "Plain job", "Saved job" }, Titles(r));
        Assert.Equal(2, r.Total);
    }

    [Fact]
    public async Task Jobs_can_show_only_saved_only_dismissed_or_all()
    {
        var (db, _, _, _) = await Seed();
        var svc = new JobQueryService(db);
        Assert.Equal(new[] { "Saved job" }, Titles(await svc.ListForUserAsync("u", new UserJobFilter(State: JobListState.Saved))));
        Assert.Equal(new[] { "Dismissed job" }, Titles(await svc.ListForUserAsync("u", new UserJobFilter(State: JobListState.Dismissed))));
        Assert.Equal(3, (await svc.ListForUserAsync("u", new UserJobFilter(State: JobListState.All))).Total);
    }

    [Fact]
    public async Task Another_users_dismissal_does_not_hide_a_job_for_me()
    {
        var (db, _, _, _) = await Seed();
        var r = await new JobQueryService(db).ListForUserAsync("u", new UserJobFilter());
        Assert.Contains(r.Items, i => i.Job.Title == "Plain job");               // "other" dismissed it, "u" did not
        var theirs = await new JobQueryService(db).ListForUserAsync("other", new UserJobFilter());
        Assert.DoesNotContain(theirs.Items, i => i.Job.Title == "Plain job");
    }

    [Fact]
    public async Task Flags_are_filled_in_for_each_item_and_on_the_details_page()
    {
        var (db, saved, dismissed, plain) = await Seed();
        var svc = new JobQueryService(db);
        var all = (await svc.ListForUserAsync("u", new UserJobFilter(State: JobListState.All))).Items.ToDictionary(i => i.Job.Title);
        Assert.True(all["Saved job"].IsSaved);
        Assert.True(all["Dismissed job"].IsDismissed);
        Assert.False(all["Plain job"].IsSaved || all["Plain job"].IsDismissed);

        Assert.True((await svc.GetForUserAsync("u", saved.Id))!.IsSaved);
        Assert.True((await svc.GetForUserAsync("u", dismissed.Id))!.IsDismissed);
        Assert.False((await svc.GetForUserAsync("u", plain.Id))!.IsDismissed);   // not affected by "other"
    }

    [Fact]
    public async Task Matches_follow_the_same_rules()
    {
        var (db, _, _, _) = await Seed();
        var svc = new MatchQueryService(db);

        var active = await svc.ListAsync("u", new MatchListFilter());
        Assert.Equal(new[] { 90, 70 }, active.Items.Select(i => i.Result.MatchScore));            // the 95 is dismissed
        Assert.True(active.Items[0].IsSaved);

        Assert.Equal(new[] { 90 }, (await svc.ListAsync("u", new MatchListFilter(State: JobListState.Saved))).Items.Select(i => i.Result.MatchScore));
        Assert.Equal(new[] { 95 }, (await svc.ListAsync("u", new MatchListFilter(State: JobListState.Dismissed))).Items.Select(i => i.Result.MatchScore));
        Assert.Equal(3, (await svc.ListAsync("u", new MatchListFilter(State: JobListState.All))).Total);
    }

    [Fact]
    public async Task State_of_one_job_is_per_user()
    {
        var (db, saved, _, _) = await Seed();
        var svc = new MatchQueryService(db);
        Assert.Equal((true, false), await svc.StateOfAsync("u", saved.Id));
        Assert.Equal((false, false), await svc.StateOfAsync("someone", saved.Id));
    }
}

public class DashboardPhaseFTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static JobMatchResult Match(string user, Job job, int score, string[]? matching = null, string[]? missing = null) => new()
    {
        UserId = user, JobId = job.Id, CVProfileId = 1, MatchScore = score,
        MatchingSkillsJson = JsonSerializer.Serialize(matching ?? new string[0]),
        MissingSkillsJson = JsonSerializer.Serialize(missing ?? new string[0])
    };

    private static async Task<(AppDbContext Db, List<Job> Jobs)> Seed()
    {
        var db = NewDb();
        var jobs = Enumerable.Range(1, 6).Select(i => new Job
        {
            Source = i % 2 == 0 ? "Greenhouse" : "Jooble", ExternalId = $"{i}", Title = $"Job {i}", CompanyName = "Acme", Location = "Cairo",
            JobUrl = $"https://example.test/{i}", ContentHash = $"h{i}", DiscoveredAt = DateTime.UtcNow
        }).ToList();
        db.Jobs.AddRange(jobs);
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u", JobTitle = "Backend", MinimumMatchScore = 70, IsActive = true });
        await db.SaveChangesAsync();
        return (db, jobs);
    }

    [Fact]
    public async Task Strong_and_matching_counts_ignore_dismissed_jobs_and_other_users()
    {
        var (db, j) = await Seed();
        db.JobMatchResults.AddRange(
            Match("u", j[0], 95), Match("u", j[1], 82), Match("u", j[2], 75), Match("u", j[3], 50),
            Match("u", j[4], 99),                       // will be dismissed
            Match("other", j[5], 99));
        db.UserJobStates.Add(new UserJobState { UserId = "u", JobId = j[4].Id, IsDismissed = true });
        await db.SaveChangesAsync();

        var s = await new DashboardService(db).GetAsync("u");

        Assert.Equal(2, s.StrongMatches);               // 95 and 82 (>= 80), not the dismissed 99, not the other user's
        Assert.Equal(3, s.MatchingJobs);                // >= the user's 70 threshold: 95, 82, 75
        Assert.Equal(70, s.MatchThreshold);
    }

    [Fact]
    public async Task Saved_count_and_search_switch_are_reported()
    {
        var (db, j) = await Seed();
        db.UserJobStates.AddRange(
            new UserJobState { UserId = "u", JobId = j[0].Id, IsSaved = true },
            new UserJobState { UserId = "u", JobId = j[1].Id, IsSaved = true },
            new UserJobState { UserId = "other", JobId = j[2].Id, IsSaved = true });
        db.Users.Add(new ApplicationUser { Id = "u", UserName = "u@t.dev", Email = "u@t.dev", SearchEnabled = false });
        await db.SaveChangesAsync();

        var s = await new DashboardService(db).GetAsync("u");
        Assert.Equal(2, s.SavedJobs);
        Assert.False(s.SearchEnabled);
        Assert.True((await new DashboardService(db).GetAsync("nobody")).SearchEnabled);   // default is on
    }

    [Fact]
    public async Task Top_matches_show_source_skills_and_the_original_link()
    {
        var (db, j) = await Seed();
        db.JobMatchResults.Add(Match("u", j[1], 91,
            matching: new[] { "C#", "SQL", "Docker", "Azure", "Git", "Linux" }, missing: new[] { "Kafka" }));
        db.UserJobStates.Add(new UserJobState { UserId = "u", JobId = j[1].Id, IsSaved = true });
        await db.SaveChangesAsync();

        var card = Assert.Single((await new DashboardService(db).GetAsync("u")).TopMatches);
        Assert.Equal("Greenhouse", card.Source);
        Assert.Equal(91, card.Score);
        Assert.Equal(new[] { "C#", "SQL", "Docker", "Azure" }, card.MatchingSkills);        // the first few only
        Assert.Equal(new[] { "Kafka" }, card.MissingSkills);
        Assert.Equal("https://example.test/2", card.JobUrl);
        Assert.True(card.IsSaved);
    }

    [Fact]
    public async Task Top_matches_are_the_best_five_that_are_not_dismissed()
    {
        var (db, j) = await Seed();
        for (var i = 0; i < 6; i++) db.JobMatchResults.Add(Match("u", j[i], 60 + i * 5));      // 60..85
        db.UserJobStates.Add(new UserJobState { UserId = "u", JobId = j[5].Id, IsDismissed = true });   // the 85 is dismissed
        await db.SaveChangesAsync();

        var top = (await new DashboardService(db).GetAsync("u")).TopMatches;
        Assert.Equal(new[] { 80, 75, 70, 65, 60 }, top.Select(c => c.Score));
    }

    [Fact]
    public async Task Recent_searches_are_only_those_run_for_the_users_own_profiles()
    {
        var (db, _) = await Seed();
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "other", JobTitle = "Designer", IsActive = true });
        await db.SaveChangesAsync();
        var mine =JobDiscoveryService.KeyFor(await db.UserJobPreferences.FirstAsync(p => p.UserId == "u"));
        var theirs = JobDiscoveryService.KeyFor(await db.UserJobPreferences.FirstAsync(p => p.UserId == "other"));
        db.SearchExecutionLogs.AddRange(
            new SearchExecutionLog { SourceKey = "Jooble", Query = mine, ResultCount = 7, NewJobCount = 3, Status = SearchStatus.Success, StartedAt = DateTime.UtcNow.AddMinutes(-5) },
            new SearchExecutionLog { SourceKey = "Adzuna", Query = mine, Status = SearchStatus.Failed, StartedAt = DateTime.UtcNow.AddMinutes(-1) },
            new SearchExecutionLog { SourceKey = "Jooble", Query = theirs, ResultCount = 99, Status = SearchStatus.Success, StartedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var recent = (await new DashboardService(db).GetAsync("u")).RecentSearches;

        Assert.Equal(new[] { "Adzuna", "Jooble" }, recent.Select(r => r.Source));          // newest first, nothing of the other user's
        Assert.Equal(SearchStatus.Failed, recent[0].Status);
        Assert.Equal((7, 3), (recent[1].ResultCount, recent[1].NewJobCount));
        Assert.Equal("Backend", recent[1].Search);
    }

    [Fact]
    public async Task Recent_searches_are_capped_at_eight()
    {
        var (db, _) = await Seed();
        var mine = JobDiscoveryService.KeyFor(await db.UserJobPreferences.FirstAsync());
        for (var i = 0; i < 12; i++)
            db.SearchExecutionLogs.Add(new SearchExecutionLog { SourceKey = "Jooble", Query = mine, StartedAt = DateTime.UtcNow.AddMinutes(-i) });
        await db.SaveChangesAsync();
        Assert.Equal(8, (await new DashboardService(db).GetAsync("u")).RecentSearches.Count);
    }

    [Fact]
    public async Task A_search_that_discovery_really_ran_shows_up_on_the_dashboard()
    {
        var (db, _) = await Seed();
        var src = new OneJobSource();
        var discovery = new JobDiscoveryService(db, new IJobSource[] { src },
            new JobIngestionService(db, NullLogger<JobIngestionService>.Instance), NullLogger<JobDiscoveryService>.Instance);
        await discovery.DiscoverAsync();

        var recent = Assert.Single((await new DashboardService(db).GetAsync("u")).RecentSearches);
        Assert.Equal("Fake", recent.Source);
        Assert.Equal("Backend", recent.Search);
    }

    private class OneJobSource : IJobSource
    {
        public string Name => "Fake";
        public Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria c, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobDto>>(new[] { new JobDto { Source = "Fake", ExternalId = "x1", Title = "Backend Dev" } });
        public Task<JobDto?> GetDetailsAsync(string id, CancellationToken ct = default) => Task.FromResult<JobDto?>(null);
    }

    [Theory]
    [InlineData("titles=Backend|Dev; kw=C#; excl=; loc=Egypt; mode=Remote", "Backend, Dev")]
    [InlineData("titles=QA Engineer; kw=; excl=; loc=; mode=Any", "QA Engineer")]
    public void Search_text_shows_only_the_job_titles(string query, string expected) =>
        Assert.Equal(expected, DashboardService.TitlesOf(query));
}

public class ThresholdTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task The_threshold_is_set_on_all_of_the_users_profiles_and_only_theirs()
    {
        using var db = NewDb();
        db.UserJobPreferences.AddRange(
            new UserJobPreference { UserId = "u", JobTitle = "A", MinimumMatchScore = 80, IsActive = true },
            new UserJobPreference { UserId = "u", JobTitle = "B", MinimumMatchScore = 60, IsActive = false },
            new UserJobPreference { UserId = "other", JobTitle = "C", MinimumMatchScore = 80, IsActive = true });
        await db.SaveChangesAsync();

        var (ok, _) = await new PreferenceService(db).SetThresholdForAllAsync("u", 65);

        Assert.True(ok);
        Assert.Equal(new[] { 65, 65 }, await db.UserJobPreferences.Where(p => p.UserId == "u").Select(p => p.MinimumMatchScore).ToListAsync());
        Assert.Equal(80, (await db.UserJobPreferences.SingleAsync(p => p.UserId == "other")).MinimumMatchScore);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-5)]
    public async Task Out_of_range_scores_are_refused_and_change_nothing(int score)
    {
        using var db = NewDb();
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u", JobTitle = "A", MinimumMatchScore = 80, IsActive = true });
        await db.SaveChangesAsync();

        var (ok, error) = await new PreferenceService(db).SetThresholdForAllAsync("u", score);

        Assert.False(ok);
        Assert.Contains("between 1 and 100", error);
        Assert.Equal(80, (await db.UserJobPreferences.SingleAsync()).MinimumMatchScore);
    }

    [Fact]
    public async Task Without_a_profile_there_is_nothing_to_set()
    {
        using var db = NewDb();
        var (ok, error) = await new PreferenceService(db).SetThresholdForAllAsync("u", 70);
        Assert.False(ok);
        Assert.Contains("search profile", error);
    }
}
