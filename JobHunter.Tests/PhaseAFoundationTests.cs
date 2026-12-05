using JobHunter.Application.Jobs;
using JobHunter.Application.Mailboxes;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JobHunter.Tests;

/// <summary>Uses SQLite so unique indexes are really enforced (the in-memory provider ignores them).</summary>
public class PhaseAFoundationTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;

    public PhaseAFoundationTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private async Task<(ApplicationUser User, Job Job)> SeedUserAndJob(string name = "u", bool searchEnabled = true)
    {
        var user = new ApplicationUser { UserName = $"{name}@t.dev", Email = $"{name}@t.dev", SearchEnabled = searchEnabled };
        var job = new Job { Source = "S", ExternalId = Guid.NewGuid().ToString(), Title = "Backend Dev", ContentHash = Guid.NewGuid().ToString("N") };
        _db.Users.Add(user); _db.Jobs.Add(job);
        await _db.SaveChangesAsync();
        return (user, job);
    }

    [Fact]
    public async Task Known_sources_are_seeded_and_tavily_starts_disabled()
    {
        var sources = await _db.JobSources.ToListAsync();
        Assert.Equal(9, sources.Count);
        Assert.Equal(new[] { "Tavily" }, sources.Where(s => !s.IsEnabled).Select(s => s.Key));
        Assert.Equal(JobSourceKind.AlertEmail, sources.Single(s => s.Key == "Wuzzuf").Kind);
        Assert.Equal(sources.Count, sources.Select(s => s.Key).Distinct().Count());
    }

    [Fact]
    public async Task Source_keys_are_unique()
    {
        _db.JobSources.Add(new JobSource { Key = "Greenhouse", DisplayName = "dup" });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_user_has_one_state_row_per_job()
    {
        var (u, j) = await SeedUserAndJob();
        _db.UserJobStates.Add(new UserJobState { UserId = u.Id, JobId = j.Id, IsSaved = true });
        await _db.SaveChangesAsync();
        _db.UserJobStates.Add(new UserJobState { UserId = u.Id, JobId = j.Id, IsDismissed = true });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_job_notifies_a_user_only_once_per_type_but_other_users_and_types_are_independent()
    {
        var (u1, j) = await SeedUserAndJob("a");
        var u2 = new ApplicationUser { UserName = "b@t.dev", Email = "b@t.dev" };
        _db.Users.Add(u2); await _db.SaveChangesAsync();

        _db.Notifications.Add(new Notification { UserId = u1.Id, JobId = j.Id, Type = NotificationType.MatchThreshold, Title = "t" });
        _db.Notifications.Add(new Notification { UserId = u2.Id, JobId = j.Id, Type = NotificationType.MatchThreshold, Title = "t" });
        _db.Notifications.Add(new Notification { UserId = u1.Id, JobId = j.Id, Type = NotificationType.System, Title = "t" });
        await _db.SaveChangesAsync();                                   // all three are allowed

        _db.Notifications.Add(new Notification { UserId = u1.Id, JobId = j.Id, Type = NotificationType.MatchThreshold, Title = "again" });
        await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [Fact]
    public async Task Notifications_without_a_job_are_not_limited()
    {
        var (u, _) = await SeedUserAndJob();
        _db.Notifications.Add(new Notification { UserId = u.Id, Type = NotificationType.System, Title = "a" });
        _db.Notifications.Add(new Notification { UserId = u.Id, Type = NotificationType.System, Title = "b" });
        await _db.SaveChangesAsync();
        Assert.Equal(2, await _db.Notifications.CountAsync());
    }

    [Fact]
    public async Task Deleting_a_job_removes_its_user_state_and_notifications_but_keeps_search_logs()
    {
        var (u, j) = await SeedUserAndJob();
        _db.UserJobStates.Add(new UserJobState { UserId = u.Id, JobId = j.Id, IsSaved = true });
        _db.Notifications.Add(new Notification { UserId = u.Id, JobId = j.Id, Type = NotificationType.MatchThreshold, Title = "t" });
        _db.SearchExecutionLogs.Add(new SearchExecutionLog { UserId = u.Id, SourceKey = "Greenhouse", Status = SearchStatus.Success });
        await _db.SaveChangesAsync();

        _db.Jobs.Remove(j);
        await _db.SaveChangesAsync();

        Assert.Empty(_db.UserJobStates);
        Assert.Empty(_db.Notifications);
        Assert.Single(_db.SearchExecutionLogs);
    }

    [Fact]
    public async Task New_users_have_search_enabled_by_default()
    {
        var u = new ApplicationUser { UserName = "x@t.dev", Email = "x@t.dev" };
        _db.Users.Add(u); await _db.SaveChangesAsync();
        Assert.True((await _db.Users.SingleAsync()).SearchEnabled);
    }

    [Fact]
    public async Task New_jobs_get_a_last_seen_time()
    {
        var ingestion = new JobIngestionService(_db, NullLogger<JobIngestionService>.Instance);
        await ingestion.IngestAsync(new[] { new JobDto { Source = "S", ExternalId = "1", Title = "Dev" } });
        var job = await _db.Jobs.SingleAsync();
        Assert.NotNull(job.LastSeenAt);
    }

    // ---------- the new switches are respected by the pipeline ----------

    private class CountingSource(string name) : IJobSource
    {
        public int Calls;
        public string Name => name;
        public Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria c, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<JobDto>>(new[] { new JobDto { Source = name, ExternalId = "1", Title = "Backend Dev" } });
        }
        public Task<JobDto?> GetDetailsAsync(string id, CancellationToken ct = default) => Task.FromResult<JobDto?>(null);
    }

    private JobDiscoveryService Discovery(params IJobSource[] sources) =>
        new(_db, sources, new JobIngestionService(_db, NullLogger<JobIngestionService>.Instance), NullLogger<JobDiscoveryService>.Instance);

    [Fact]
    public async Task Discovery_skips_a_source_switched_off_in_the_sources_table()
    {
        var (u, _) = await SeedUserAndJob();
        _db.UserJobPreferences.Add(new UserJobPreference { UserId = u.Id, JobTitle = "Backend", IsActive = true });
        await _db.SaveChangesAsync();
        var on = new CountingSource("Greenhouse");
        var off = new CountingSource("Tavily");          // seeded as disabled

        await Discovery(on, off).DiscoverAsync();

        Assert.Equal(1, on.Calls);
        Assert.Equal(0, off.Calls);
    }

    [Fact]
    public async Task Discovery_ignores_profiles_of_users_who_paused_searching()
    {
        var (paused, _) = await SeedUserAndJob("paused", searchEnabled: false);
        _db.UserJobPreferences.Add(new UserJobPreference { UserId = paused.Id, JobTitle = "Backend", IsActive = true });
        await _db.SaveChangesAsync();
        var src = new CountingSource("Greenhouse");

        var summary = await Discovery(src).DiscoverAsync();

        Assert.Equal(0, summary.Profiles);
        Assert.Equal(0, src.Calls);
    }

    [Fact]
    public async Task Alert_mailboxes_of_paused_users_are_not_read()
    {
        var (paused, _) = await SeedUserAndJob("paused", searchEnabled: false);
        _db.UserMailboxes.Add(new UserMailbox { UserId = paused.Id, Provider = "gmail", Host = "imap.gmail.com", Username = "p@gmail.com", EncryptedPassword = "x" });
        await _db.SaveChangesAsync();

        var reader = new NeverReader();
        var sync = new AlertSyncService(_db, reader, new NoProtector(), new JobIngestionService(_db, NullLogger<JobIngestionService>.Instance), NullLogger<AlertSyncService>.Instance);
        Assert.Equal(0, (await sync.SyncAllAsync()).Mailboxes);
        Assert.False(reader.Called);
    }

    private class NeverReader : IAlertMailboxReader
    {
        public bool Called;
        public Task<IReadOnlyList<JobDto>> ReadAsync(MailboxCredentials c, CancellationToken ct = default) { Called = true; return Task.FromResult<IReadOnlyList<JobDto>>(new List<JobDto>()); }
    }
    private class NoProtector : ISecretProtector
    {
        public string Protect(string p) => p;
        public string? Unprotect(string v) => v;
    }
}
