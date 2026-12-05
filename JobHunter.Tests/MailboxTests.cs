using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Application.Mailboxes;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace JobHunter.Tests;

public class MailboxTests
{
    private class FakeProtector : ISecretProtector
    {
        public string Protect(string plain) => "enc:" + plain;
        public string? Unprotect(string v) => v.StartsWith("enc:") ? v[4..] : null;
    }

    private class FakeReader : IAlertMailboxReader
    {
        public Func<MailboxCredentials, IReadOnlyList<JobDto>> Behavior { get; set; } = _ => new List<JobDto>();
        public List<MailboxCredentials> Calls { get; } = new();
        public Task<IReadOnlyList<JobDto>> ReadAsync(MailboxCredentials c, CancellationToken ct = default)
        { Calls.Add(c); return Task.FromResult(Behavior(c)); }
    }

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static JobDto Li(string id, string title = "Backend Dev") =>
        new() { Source = "LinkedIn", ExternalId = $"li:{id}", Title = title, CompanyName = "Acme", JobUrl = $"https://www.linkedin.com/jobs/view/{id}" };

    // ---------- settings ----------

    [Fact]
    public async Task Save_encrypts_password_and_uses_fixed_provider_host()
    {
        using var db = NewDb();
        var svc = new MailboxService(db, new FakeProtector());
        var (ok, _) = await svc.SaveAsync("u1", "gmail", "me@gmail.com", "abcd efgh ijkl mnop", true);
        Assert.True(ok);
        var box = await db.UserMailboxes.SingleAsync();
        Assert.Equal("imap.gmail.com", box.Host);
        Assert.Equal("enc:abcdefghijklmnop", box.EncryptedPassword);   // spaces removed, only the protected value is stored
    }

    [Theory]
    [InlineData("evil", "me@gmail.com", "pw")]                 // unknown provider: no arbitrary hosts
    [InlineData("gmail", "not-an-email", "pw")]
    [InlineData("gmail", "me@gmail.com", "")]                  // password required the first time
    public async Task Save_rejects_bad_input(string provider, string user, string pw)
    {
        using var db = NewDb();
        Assert.False((await new MailboxService(db, new FakeProtector()).SaveAsync("u1", provider, user, pw, true)).Ok);
        Assert.Empty(db.UserMailboxes);
    }

    [Fact]
    public async Task Empty_password_on_update_keeps_the_saved_one_and_remove_deletes_it()
    {
        using var db = NewDb();
        var svc = new MailboxService(db, new FakeProtector());
        await svc.SaveAsync("u1", "gmail", "me@gmail.com", "secret", true);
        await svc.SaveAsync("u1", "gmail", "me@gmail.com", "", false);
        var box = await db.UserMailboxes.SingleAsync();
        Assert.Equal("enc:secret", box.EncryptedPassword);
        Assert.False(box.IsEnabled);

        Assert.True(await svc.RemoveAsync("u1"));
        Assert.Empty(db.UserMailboxes);
    }

    [Fact]
    public async Task Users_only_see_their_own_mailbox()
    {
        using var db = NewDb();
        var svc = new MailboxService(db, new FakeProtector());
        await svc.SaveAsync("u1", "gmail", "a@gmail.com", "pw", true);
        Assert.Null(await svc.GetAsync("u2"));
        Assert.False(await svc.RemoveAsync("u2"));
        Assert.Single(db.UserMailboxes);
    }

    // ---------- sync ----------

    private static async Task<(AppDbContext Db, FakeReader Reader, AlertSyncService Sync)> Setup(params string[] users)
    {
        var db = NewDb();
        var protector = new FakeProtector();
        foreach (var u in users)
            db.UserMailboxes.Add(new UserMailbox { UserId = u, Provider = "gmail", Host = "imap.gmail.com", Username = $"{u}@gmail.com", EncryptedPassword = protector.Protect("pw-" + u) });
        await db.SaveChangesAsync();
        var reader = new FakeReader();
        return (db, reader, new AlertSyncService(db, reader, protector, new JobIngestionService(db, NullLogger<JobIngestionService>.Instance), NullLogger<AlertSyncService>.Instance));
    }

    [Fact]
    public async Task Sync_stores_jobs_once_and_links_them_to_each_user_separately()
    {
        var (db, reader, sync) = await Setup("u1", "u2");
        reader.Behavior = c => c.User.StartsWith("u1") ? new[] { Li("111111", "Dev A"), Li("222222", "Dev B") } : new[] { Li("222222", "Dev B") };

        var s = await sync.SyncAllAsync();
        Assert.Equal(2, s.Mailboxes);
        Assert.Equal(2, await db.Jobs.CountAsync());                                   // job 222222 stored once
        Assert.Equal(2, await db.UserJobLeads.CountAsync(l => l.UserId == "u1"));
        Assert.Equal(1, await db.UserJobLeads.CountAsync(l => l.UserId == "u2"));      // u2 does not get u1's other job
        Assert.Equal("pw-u1", reader.Calls.Single(c => c.User == "u1@gmail.com").Password);
    }

    [Fact]
    public async Task Sync_skips_mailboxes_checked_recently_and_disabled_ones()
    {
        var (db, reader, sync) = await Setup("u1", "u2");
        var boxes = await db.UserMailboxes.ToListAsync();
        boxes[0].LastCheckedAt = DateTime.UtcNow.AddMinutes(-2);
        boxes[1].IsEnabled = false;
        await db.SaveChangesAsync();

        Assert.Equal(0, (await sync.SyncAllAsync()).Mailboxes);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task One_failing_mailbox_does_not_stop_the_others_and_is_switched_off_after_repeated_failures()
    {
        var (db, reader, sync) = await Setup("bad", "good");
        reader.Behavior = c => c.User.StartsWith("bad") ? throw new MailboxException("Login failed.") : new[] { Li("333333") };

        for (var i = 0; i < AlertSyncService.MaxFailures; i++)
        {
            await sync.SyncAllAsync();
            foreach (var b in await db.UserMailboxes.ToListAsync()) b.LastCheckedAt = DateTime.UtcNow.AddHours(-1); // due again
            await db.SaveChangesAsync();
        }

        var bad = await db.UserMailboxes.SingleAsync(m => m.UserId == "bad");
        var good = await db.UserMailboxes.SingleAsync(m => m.UserId == "good");
        Assert.False(bad.IsEnabled);
        Assert.Contains("Login failed", bad.LastError);
        Assert.True(good.IsEnabled);
        Assert.Null(good.LastError);
        Assert.Equal(1, await db.Jobs.CountAsync());
    }

    [Fact]
    public async Task Undecryptable_password_gives_a_clear_error_without_calling_the_reader()
    {
        var (db, reader, sync) = await Setup("u1");
        (await db.UserMailboxes.SingleAsync()).EncryptedPassword = "garbage";
        await db.SaveChangesAsync();
        await sync.SyncAllAsync();
        Assert.Empty(reader.Calls);
        Assert.Contains("password", (await db.UserMailboxes.SingleAsync()).LastError, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- leads ----------

    private class FixedMatcher : IJobMatchingService
    {
        public Task<MatchOutcome> MatchAsync(CvData cv, JobDto job, UserJobPreference? p, CancellationToken ct = default) =>
            Task.FromResult(new MatchOutcome(70, new string[0], new string[0], "e", "l", "x", new MatchDetails(70, 70, 70, 70, 70, false, null) { ScoringVersion = 2 }));
    }

    [Fact]
    public async Task Jobs_from_a_users_alerts_are_scored_for_that_user_even_if_the_title_does_not_fit()
    {
        using var db = NewDb();
        var cv = new UserCV { UserId = "u1", FileName = "a.pdf", FilePath = "p", FileType = "pdf", IsActive = true,
            Profile = new CVProfile { ExtractedDataJson = JsonSerializer.Serialize(new CvData(), new JsonSerializerOptions(JsonSerializerDefaults.Web)) } };
        db.UserCVs.Add(cv);
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u1", JobTitle = "Backend Engineer", IsActive = true });
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u2", JobTitle = "Backend Engineer", IsActive = true });
        var job = new Job { Source = "LinkedIn", ExternalId = "li:1", Title = "Platform Wizard", ContentHash = "h" };   // fits no profile
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        db.UserJobLeads.Add(new UserJobLead { UserId = "u1", JobId = job.Id, Origin = "LinkedInAlert" });
        await db.SaveChangesAsync();

        var run = await new MatchRunService(db, new FixedMatcher(), NullLogger<MatchRunService>.Instance).RunAsync();
        Assert.Equal(1, run.Stored);
        Assert.Equal("u1", (await db.JobMatchResults.SingleAsync()).UserId);   // not scored for anyone else
    }

    [Fact]
    public async Task Manually_added_job_is_linked_to_the_adding_user()
    {
        using var db = NewDb();
        var svc = new ManualJobService(db, new JobIngestionService(db, NullLogger<JobIngestionService>.Instance));
        var r = await svc.AddAsync("u1", new ManualJobInput("Platform Wizard", "Acme", null, null, null));
        var lead = await db.UserJobLeads.SingleAsync();
        Assert.Equal("u1", lead.UserId);
        Assert.Equal(r.JobId, lead.JobId);
        Assert.Equal("Manual", lead.Origin);

        await svc.AddAsync("u1", new ManualJobInput("Platform Wizard", "Acme", null, null, null));   // again: still one link
        Assert.Equal(1, await db.UserJobLeads.CountAsync());
    }
}
