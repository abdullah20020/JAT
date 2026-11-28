using System.Text.Json;
using JobHunter.Application.Applications;
using JobHunter.Application.Cvs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JobHunter.Tests;

public class RecruitmentEmailExtractorTests
{
    [Theory]
    [InlineData("Send your CV to careers@acme.com today.", "careers@acme.com")]
    [InlineData("Apply: Jobs@Acme.com.", "jobs@acme.com")]
    [InlineData("Email jane.doe@startup.io", "jane.doe@startup.io")]
    public void Finds_explicit_address(string text, string expected) =>
        Assert.Equal(expected, RecruitmentEmailExtractor.Find(text));

    [Theory]
    [InlineData("Contact privacy@acme.com for data requests.")]
    [InlineData("Do not reply to noreply@acme.com")]
    [InlineData("Images: logo@2x.png")]
    [InlineData("Write to a@acme.com or b@acme.com")]          // ambiguous: never guess
    [InlineData("Apply on our website.")]
    [InlineData(null)]
    public void Rejects_unusable_or_ambiguous(string? text) => Assert.Null(RecruitmentEmailExtractor.Find(text));

    [Fact]
    public void Prefers_single_recruiting_address_when_several() =>
        Assert.Equal("careers@acme.com", RecruitmentEmailExtractor.Find("careers@acme.com or bob@acme.com"));

    [Theory]
    [InlineData("a@b.co", true)]
    [InlineData("not-an-email", false)]
    [InlineData("a@b.co, c@d.co", false)]
    [InlineData("", false)]
    public void Validates_format(string email, bool ok) => Assert.Equal(ok, RecruitmentEmailExtractor.IsValidFormat(email));
}

public class DraftTests
{
    private class FakeLlm(string? response, bool configured = true) : ILlmClient
    {
        public bool IsConfigured => configured;
        public Task<string> CompleteAsync(string s, string u, CancellationToken ct = default) =>
            response is null ? throw new InvalidOperationException("down") : Task.FromResult(response);
    }

    private static readonly CvData Cv = new() { TotalExperienceYears = 5, TechnicalSkills = { "C#", "SQL" },
        PreviousPositions = { new CvPosition { Title = "Backend Engineer" } } };
    private static readonly Job J = new() { Title = "Backend Developer", CompanyName = "Acme" };

    private static ApplicationDraftService Svc(string? resp, bool configured = true) =>
        new(new FakeLlm(resp, configured), NullLogger<ApplicationDraftService>.Instance);

    [Fact]
    public async Task Template_uses_only_cv_facts()
    {
        var d = await Svc(null, configured: false).CreateAsync(Cv, J, "Jane Doe", new[] { "C#" });
        Assert.Contains("Backend Developer", d.Subject);
        Assert.Contains("5 years", d.Body);
        Assert.Contains("C#", d.Body);
        Assert.Contains("Jane Doe", d.Body);
    }

    [Fact]
    public async Task Valid_ai_draft_is_used()
    {
        var d = await Svc("""{"subject":"Hello","body":"Short mail. CV attached.","coverLetter":"Letter."}""").CreateAsync(Cv, J, "Jane", new string[0]);
        Assert.Equal("Hello", d.Subject);
    }

    [Theory]
    [InlineData("""{"subject":"S","body":"Visit http://evil.test now","coverLetter":"x"}""")]
    [InlineData("""{"subject":"S","body":"mail me at x@evil.test","coverLetter":"x"}""")]
    [InlineData("""{"subject":"","body":"b","coverLetter":"c"}""")]
    [InlineData("not json")]
    public async Task Unsafe_or_invalid_ai_draft_falls_back_to_template(string resp)
    {
        var d = await Svc(resp).CreateAsync(Cv, J, "Jane", new string[0]);
        Assert.Contains("Application for Backend Developer", d.Subject);
    }

    [Fact]
    public async Task Ai_failure_falls_back_to_template()
    {
        var d = await Svc(null).CreateAsync(Cv, J, "Jane", new string[0]);
        Assert.Contains("Application for", d.Subject);
    }
}

public class ApplicationWorkflowTests : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    private readonly AppDbContext _db;
    private readonly FakeSender _sender = new();
    private readonly FakeQueue _queue = new();
    private readonly JobApplicationService _svc;

    private class FakeSender : IEmailSender
    {
        public bool IsConfigured { get; set; } = true;
        public bool Fail { get; set; }
        public List<EmailMessage> Sent { get; } = new();
        public Task<string?> SendAsync(EmailMessage m, CancellationToken ct = default)
        {
            if (Fail) throw new InvalidOperationException("smtp down");
            Sent.Add(m with { Attachment = m.Attachment is null ? null : m.Attachment with { Content = Stream.Null } });
            return Task.FromResult<string?>("<id@test>");
        }
    }
    private class FakeQueue : IApplicationSendQueue { public List<int> Ids { get; } = new(); public void Enqueue(int id) => Ids.Add(id); }
    private class FakeStorage : ICvFileStorage
    {
        public Task<string> SaveAsync(string u, Stream c, string e, CancellationToken ct = default) => Task.FromResult("x");
        public Stream Open(string p) => new MemoryStream(new byte[] { 1, 2, 3 });
        public void Delete(string p) { }
    }
    private class NoLlm : ILlmClient { public bool IsConfigured => false; public Task<string> CompleteAsync(string s, string u, CancellationToken c = default) => throw new InvalidOperationException(); }

    public ApplicationWorkflowTests()
    {
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _svc = new JobApplicationService(_db, new ApplicationDraftService(new NoLlm(), NullLogger<ApplicationDraftService>.Instance),
            _sender, new FakeStorage(), _queue, NullLogger<JobApplicationService>.Instance);
    }

    public void Dispose() { _db.Dispose(); _conn.Dispose(); }

    private async Task<(string UserId, JobMatchResult Match)> Seed(string description, int score = 90, bool autoApply = false, string source = "Greenhouse", string? url = "https://x.test/job")
    {
        var user = new ApplicationUser { UserName = "u@test.dev", Email = "u@test.dev", FullName = "Jane Doe", AutoApplyEnabled = autoApply };
        _db.Users.Add(user);
        var cv = new UserCV { UserId = user.Id, FileName = "cv.pdf", FilePath = "p", FileType = "pdf", IsActive = true,
            Profile = new CVProfile { ExtractedDataJson = JsonSerializer.Serialize(new CvData { TotalExperienceYears = 4, TechnicalSkills = { "C#" } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) } };
        _db.UserCVs.Add(cv);
        var job = new Job { Source = source, ExternalId = Guid.NewGuid().ToString(), Title = "Backend Dev", CompanyName = "Acme", Description = description, JobUrl = url, ContentHash = Guid.NewGuid().ToString("N") };
        _db.Jobs.Add(job);
        await _db.SaveChangesAsync();
        var match = new JobMatchResult { UserId = user.Id, JobId = job.Id, CVProfileId = cv.Profile.Id, MatchScore = score };
        _db.JobMatchResults.Add(match);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return (user.Id, match);
    }

    [Fact]
    public async Task Email_job_below_threshold_gets_no_application()
    {
        await Seed("Send CV to careers@acme.com", score: 70);
        var r = await _svc.PrepareApplicationsAsync();
        Assert.Equal(0, r.Created);
    }

    [Fact]
    public async Task Email_job_creates_pending_approval_draft_and_is_idempotent()
    {
        var (uid, _) = await Seed("Send CV to careers@acme.com");
        Assert.Equal(1, (await _svc.PrepareApplicationsAsync()).Created);
        Assert.Equal(0, (await _svc.PrepareApplicationsAsync()).Created);

        var app = await _db.JobApplications.SingleAsync();
        Assert.Equal(ApplicationStatus.PendingApproval, app.Status);
        Assert.Equal(ApplicationChannel.Email, app.ApplicationChannel);
        Assert.Equal("careers@acme.com", app.RecipientEmail);
        Assert.Empty(_queue.Ids);                 // nothing sent without approval
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Career_site_job_is_prepared_for_manual_application()
    {
        await Seed("No email here");
        await _svc.PrepareApplicationsAsync();
        var app = await _db.JobApplications.SingleAsync();
        Assert.Equal(ApplicationChannel.CareerSite, app.ApplicationChannel);
        Assert.Equal(ApplicationStatus.ReadyToApply, app.Status);
        Assert.Null(app.RecipientEmail);
        Assert.Empty(_queue.Ids);
    }

    [Fact]
    public async Task Linkedin_job_is_never_automated()
    {
        await Seed("No email", source: "LinkedIn", url: "https://linkedin.test/jobs/1", autoApply: true);
        await _svc.PrepareApplicationsAsync();
        var app = await _db.JobApplications.SingleAsync();
        Assert.Equal(ApplicationChannel.LinkedIn, app.ApplicationChannel);
        Assert.Empty(_queue.Ids);
    }

    [Fact]
    public async Task Job_without_any_channel_gets_no_application()
    {
        await Seed("No email", url: null);
        Assert.Equal(0, (await _svc.PrepareApplicationsAsync()).Created);
    }

    [Fact]
    public async Task Auto_apply_queues_only_when_user_enabled_it()
    {
        await Seed("Send CV to careers@acme.com", autoApply: true);
        var r = await _svc.PrepareApplicationsAsync();
        Assert.Equal(1, r.AutoQueued);
        Assert.Single(_queue.Ids);
        Assert.Equal(ApplicationStatus.ReadyToApply, (await _db.JobApplications.SingleAsync()).Status);
    }

    [Fact]
    public async Task Approve_then_send_delivers_once_and_records_result()
    {
        var (uid, _) = await Seed("Send CV to careers@acme.com");
        await _svc.PrepareApplicationsAsync();
        var id = (await _db.JobApplications.SingleAsync()).Id;

        var (ok, _) = await _svc.ApproveAsync(uid, id);
        Assert.True(ok);
        Assert.Equal(new[] { id }, _queue.Ids);

        await _svc.SendAsync(id);
        await _svc.SendAsync(id);                  // duplicate worker run must not send again

        var sent = Assert.Single(_sender.Sent);
        Assert.Equal("careers@acme.com", sent.To);
        Assert.Equal("u@test.dev", sent.ReplyTo);
        Assert.Equal("cv.pdf", sent.Attachment!.FileName);

        _db.ChangeTracker.Clear();
        var app = await _db.JobApplications.Include(a => a.Logs).SingleAsync();
        Assert.Equal(ApplicationStatus.Applied, app.Status);
        Assert.NotNull(app.AppliedAt);
        Assert.Contains(app.Logs, l => l.Action == "Sent");
    }

    [Fact]
    public async Task Unapproved_application_is_never_sent()
    {
        await Seed("Send CV to careers@acme.com");
        await _svc.PrepareApplicationsAsync();
        await _svc.SendAsync((await _db.JobApplications.SingleAsync()).Id);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Send_failure_is_recorded_and_can_be_retried()
    {
        var (uid, _) = await Seed("Send CV to careers@acme.com");
        await _svc.PrepareApplicationsAsync();
        var id = (await _db.JobApplications.SingleAsync()).Id;
        await _svc.ApproveAsync(uid, id);

        _sender.Fail = true;
        await _svc.SendAsync(id);
        _db.ChangeTracker.Clear();
        var failed = await _db.JobApplications.SingleAsync();
        Assert.Equal(ApplicationStatus.Failed, failed.Status);
        Assert.Contains("smtp down", failed.FailureReason);

        _sender.Fail = false;
        Assert.True((await _svc.RetryAsync(uid, id)).Ok);
        await _svc.SendAsync(id);
        _db.ChangeTracker.Clear();
        Assert.Equal(ApplicationStatus.Applied, (await _db.JobApplications.SingleAsync()).Status);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task Users_cannot_touch_other_users_applications()
    {
        var (_, _) = await Seed("Send CV to careers@acme.com");
        await _svc.PrepareApplicationsAsync();
        var id = (await _db.JobApplications.SingleAsync()).Id;

        Assert.False((await _svc.ApproveAsync("someone-else", id)).Ok);
        Assert.False((await _svc.SaveDraftAsync("someone-else", id, "s", "b", null)).Ok);
        Assert.Null(await _svc.GetAsync("someone-else", id));
    }

    [Fact]
    public async Task Approve_requires_configured_email_provider()
    {
        var (uid, _) = await Seed("Send CV to careers@acme.com");
        await _svc.PrepareApplicationsAsync();
        _sender.IsConfigured = false;
        var (ok, error) = await _svc.ApproveAsync(uid, (await _db.JobApplications.SingleAsync()).Id);
        Assert.False(ok);
        Assert.Contains("not configured", error);
    }

    [Fact]
    public async Task Mark_applied_only_for_non_email_channels()
    {
        var (uid, _) = await Seed("No email here");
        await _svc.PrepareApplicationsAsync();
        var id = (await _db.JobApplications.SingleAsync()).Id;
        Assert.True((await _svc.MarkAppliedAsync(uid, id)).Ok);
        Assert.True((await _svc.UpdateOutcomeAsync(uid, id, ApplicationStatus.Interview)).Ok);
        Assert.False((await _svc.UpdateOutcomeAsync(uid, id, ApplicationStatus.Applied)).Ok);
    }
}
