using JobHunter.Application.Abstractions;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Applications;

public record PrepareSummary(int Created, int AutoQueued);
public record ChannelDecision(ApplicationChannel Channel, string? RecipientEmail);

public interface IJobApplicationService
{
    /// <summary>Decides which authorized channel (if any) can be used for a job. Never invents addresses.</summary>
    ChannelDecision EvaluateChannel(Job job);
    /// <summary>Worker: creates drafts for matches at/above the threshold. Calls the AI, so never from a controller.</summary>
    Task<PrepareSummary> PrepareApplicationsAsync(CancellationToken ct = default);
    /// <summary>Worker: sends one approved email application.</summary>
    Task SendAsync(int applicationId, CancellationToken ct = default);
}

public class JobApplicationService(
    IAppDbContext db,
    ApplicationDraftService drafts,
    IEmailSender email,
    ICvFileStorage storage,
    IApplicationSendQueue queue,
    ILogger<JobApplicationService> logger) : IJobApplicationService
{
    public const int DefaultThreshold = 80;
    public const int MaxDraftsPerRun = 20;
    public const int MaxAutoSendsPerDay = 10;
    public const int LookbackDays = 14;
    private const string SendingMarker = "sending";

    // ---------------------------------------------------------------- channel rules

    public ChannelDecision EvaluateChannel(Job job)
    {
        var addr = RecruitmentEmailExtractor.Find(job.Description);
        if (addr is not null) return new(ApplicationChannel.Email, addr);
        if (string.Equals(job.Source, "LinkedIn", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(job.JobUrl))
            return new(ApplicationChannel.LinkedIn, null);   // user applies on LinkedIn themselves
        if (!string.IsNullOrEmpty(job.JobUrl)) return new(ApplicationChannel.CareerSite, null); // official page
        return new(ApplicationChannel.None, null);
    }

    // ---------------------------------------------------------------- worker: prepare

    public async Task<PrepareSummary> PrepareApplicationsAsync(CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-LookbackDays);
        var candidates = await db.JobMatchResults.AsNoTracking()
            .Include(r => r.Job).Include(r => r.CVProfile).ThenInclude(p => p.UserCV)
            .Where(r => r.CreatedAt >= cutoff && r.MatchScore >= 50 &&
                        !db.JobApplications.Any(a => a.UserId == r.UserId && a.JobId == r.JobId))
            .OrderByDescending(r => r.MatchScore).Take(200).ToListAsync(ct);

        var userIds = candidates.Select(c => c.UserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var prefs = (await db.UserJobPreferences.AsNoTracking().Where(p => userIds.Contains(p.UserId)).ToListAsync(ct))
            .ToDictionary(p => p.Id);

        var today = DateTime.UtcNow.Date;
        var autoToday = await db.JobApplications.AsNoTracking()
            .Where(a => userIds.Contains(a.UserId) && a.ApplicationChannel == ApplicationChannel.Email &&
                        (a.AppliedAt >= today || a.Status == ApplicationStatus.ReadyToApply))
            .GroupBy(a => a.UserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);

        int created = 0, auto = 0;
        foreach (var m in candidates)
        {
            if (created >= MaxDraftsPerRun) break;
            ct.ThrowIfCancellationRequested();
            if (!users.TryGetValue(m.UserId, out var user)) continue;

            var details = MatchRunService.ReadDetails(m.DetailsJson);
            var threshold = details is not null && prefs.TryGetValue(details.PreferenceId, out var p) ? p.MinimumMatchScore : DefaultThreshold;
            if (m.MatchScore < threshold) continue;

            var decision = EvaluateChannel(m.Job);
            if (decision.Channel == ApplicationChannel.None) continue;

            var cvData = CvService.ReadData(m.CVProfile) ?? new CvData();
            var name = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName! : (cvData.FullName ?? user.Email ?? "Candidate");
            var draft = await drafts.CreateAsync(cvData, m.Job, name, MatchQueryService.ReadList(m.MatchingSkillsJson), ct);

            var isEmail = decision.Channel == ApplicationChannel.Email;
            var app = new JobApplication
            {
                UserId = m.UserId,
                JobId = m.JobId,
                MatchResultId = m.Id,
                ApplicationChannel = decision.Channel,
                RecipientEmail = decision.RecipientEmail,
                EmailSubject = isEmail ? draft.Subject : null,
                EmailBody = isEmail ? draft.Body : null,
                CoverLetter = draft.CoverLetter,
                // Email needs the user's approval by default; other channels are applied manually on the official page.
                Status = isEmail ? ApplicationStatus.PendingApproval : ApplicationStatus.ReadyToApply
            };
            db.JobApplications.Add(app);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.JobApplications.Entry(app).State = EntityState.Detached; // another worker created it first
                continue;
            }
            created++;
            await LogAsync(app.Id, "Prepared", $"Channel {decision.Channel}, match score {m.MatchScore}%.", ct);

            // Opt-in automatic sending: explicit user setting, email channel only, daily cap, CV on disk.
            autoToday.TryGetValue(m.UserId, out var sentToday);
            if (isEmail && user.AutoApplyEnabled && email.IsConfigured && sentToday < MaxAutoSendsPerDay &&
                m.CVProfile.UserCV is not null)
            {
                autoToday[m.UserId] = sentToday + 1;
                app.Status = ApplicationStatus.ReadyToApply;
                await LogAsync(app.Id, "AutoApproved", "Automatic sending is enabled in the user's settings.", ct, save: false);
                await db.SaveChangesAsync(ct);
                queue.Enqueue(app.Id);
                auto++;
            }
        }

        logger.LogInformation("Applications prepared: {Created} created, {Auto} queued automatically", created, auto);
        return new PrepareSummary(created, auto);
    }

    // ---------------------------------------------------------------- worker: send

    public async Task SendAsync(int applicationId, CancellationToken ct = default)
    {
        // Atomic claim: only one worker can move an approved application into "sending".
        var claimed = await db.JobApplications
            .Where(a => a.Id == applicationId && a.Status == ApplicationStatus.ReadyToApply &&
                        a.ApplicationChannel == ApplicationChannel.Email && a.ExternalReference == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ExternalReference, SendingMarker), ct);
        if (claimed == 0)
        {
            logger.LogInformation("Application {Id} not sent: not approved, not email, or already being sent", applicationId);
            return;
        }

        var app = await db.JobApplications.Include(a => a.User)
            .Include(a => a.MatchResult!).ThenInclude(r => r.CVProfile).ThenInclude(p => p.UserCV)
            .FirstAsync(a => a.Id == applicationId, ct);

        try
        {
            var cv = app.MatchResult?.CVProfile.UserCV;
            if (!RecruitmentEmailExtractor.IsValidFormat(app.RecipientEmail)) throw new InvalidOperationException("The recipient address is missing or invalid.");
            if (string.IsNullOrWhiteSpace(app.EmailSubject) || string.IsNullOrWhiteSpace(app.EmailBody)) throw new InvalidOperationException("The email subject or body is empty.");
            if (cv is null) throw new InvalidOperationException("The CV used for this match no longer exists.");
            if (!email.IsConfigured) throw new InvalidOperationException("The email provider is not configured.");

            var body = app.EmailBody!;
            if (!string.IsNullOrWhiteSpace(app.CoverLetter) && !body.Contains(app.CoverLetter, StringComparison.Ordinal))
                body += "\n\n---\n\n" + app.CoverLetter;

            await using var file = storage.Open(cv.FilePath);
            var mime = cv.FileType == "pdf" ? "application/pdf"
                : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            var messageId = await email.SendAsync(new EmailMessage(
                app.RecipientEmail!, app.EmailSubject!, body, app.User.Email, app.User.FullName,
                new EmailAttachment(cv.FileName, mime, file)), ct);

            app.Status = ApplicationStatus.Applied;
            app.AppliedAt = DateTime.UtcNow;
            app.ExternalReference = messageId ?? "sent";
            app.FailureReason = null;
            await LogAsync(app.Id, "Sent", "Email sent with the selected CV attached.", ct, save: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            app.Status = ApplicationStatus.Failed;
            app.ExternalReference = null;
            app.FailureReason = Truncate($"{ex.GetType().Name}: {ex.Message}", 500);
            await LogAsync(app.Id, "SendFailed", app.FailureReason, ct, save: false);
            logger.LogWarning("Application {Id} failed to send ({ErrorType})", app.Id, ex.GetType().Name);
        }
        await db.SaveChangesAsync(CancellationToken.None);
    }

    // ---------------------------------------------------------------- user workflow (database only)

    public Task<List<JobApplication>> ListAsync(string userId, ApplicationStatus? status, CancellationToken ct = default) =>
        db.JobApplications.AsNoTracking().Include(a => a.Job)
            .Where(a => a.UserId == userId && (status == null || a.Status == status))
            .OrderByDescending(a => a.Status == ApplicationStatus.PendingApproval).ThenByDescending(a => a.Id)
            .Take(200).ToListAsync(ct);

    public Task<JobApplication?> GetAsync(string userId, int id, CancellationToken ct = default) =>
        db.JobApplications.AsNoTracking().Include(a => a.Job).Include(a => a.MatchResult).Include(a => a.Logs)
            .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct);

    public async Task<(bool Ok, string? Error)> SaveDraftAsync(
        string userId, int id, string? subject, string? body, string? coverLetter, CancellationToken ct = default)
    {
        var app = await Owned(userId, id, ct);
        if (app is null) return (false, "Application not found.");
        if (app.Status is not (ApplicationStatus.PendingApproval or ApplicationStatus.ReadyToApply or ApplicationStatus.Failed))
            return (false, "This application can no longer be edited.");
        if (app.ApplicationChannel == ApplicationChannel.Email && app.ExternalReference == SendingMarker)
            return (false, "This application is being sent.");

        if (app.ApplicationChannel == ApplicationChannel.Email)
        {
            if (string.IsNullOrWhiteSpace(subject) || subject.Length > 150) return (false, "Subject is required (max 150 characters).");
            if (string.IsNullOrWhiteSpace(body) || body.Length > 2500) return (false, "Body is required (max 2500 characters).");
            app.EmailSubject = subject.Trim().ReplaceLineEndings(" ");
            app.EmailBody = body.Trim();
        }
        if (coverLetter is { Length: > 4000 }) return (false, "Cover letter is too long (max 4000 characters).");
        app.CoverLetter = coverLetter?.Trim();
        await LogAsync(app.Id, "Edited", "Draft edited by the user.", ct, save: false);
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> ApproveAsync(string userId, int id, CancellationToken ct = default)
    {
        var app = await Owned(userId, id, ct);
        if (app is null) return (false, "Application not found.");
        if (app.ApplicationChannel != ApplicationChannel.Email) return (false, "Only email applications are sent automatically.");
        if (app.Status != ApplicationStatus.PendingApproval) return (false, "This application is not waiting for approval.");
        if (!RecruitmentEmailExtractor.IsValidFormat(app.RecipientEmail)) return (false, "No valid recipient address.");
        if (string.IsNullOrWhiteSpace(app.EmailSubject) || string.IsNullOrWhiteSpace(app.EmailBody)) return (false, "Subject and body are required.");
        if (!email.IsConfigured) return (false, "The email provider is not configured yet.");

        app.Status = ApplicationStatus.ReadyToApply;
        await LogAsync(app.Id, "Approved", "Approved by the user.", ct, save: false);
        await db.SaveChangesAsync(ct);
        queue.Enqueue(app.Id);
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> RetryAsync(string userId, int id, CancellationToken ct = default)
    {
        var app = await Owned(userId, id, ct);
        if (app is null) return (false, "Application not found.");
        if (app.Status != ApplicationStatus.Failed || app.ApplicationChannel != ApplicationChannel.Email) return (false, "Only failed email applications can be retried.");
        app.Status = ApplicationStatus.ReadyToApply;
        app.ExternalReference = null;
        app.FailureReason = null;
        await LogAsync(app.Id, "Retry", "Retry requested by the user.", ct, save: false);
        await db.SaveChangesAsync(ct);
        queue.Enqueue(app.Id);
        return (true, null);
    }

    /// <summary>For career-site / LinkedIn applications the user applies on the official page, then records it here.</summary>
    public async Task<(bool Ok, string? Error)> MarkAppliedAsync(string userId, int id, CancellationToken ct = default)
    {
        var app = await Owned(userId, id, ct);
        if (app is null) return (false, "Application not found.");
        if (app.ApplicationChannel == ApplicationChannel.Email) return (false, "Email applications are marked automatically when sent.");
        if (app.Status != ApplicationStatus.ReadyToApply) return (false, "This application is not ready to be marked as applied.");
        app.Status = ApplicationStatus.Applied;
        app.AppliedAt = DateTime.UtcNow;
        await LogAsync(app.Id, "MarkedApplied", "The user applied on the official page.", ct, save: false);
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> UpdateOutcomeAsync(string userId, int id, ApplicationStatus status, CancellationToken ct = default)
    {
        if (status is not (ApplicationStatus.Rejected or ApplicationStatus.Interview or ApplicationStatus.Offer))
            return (false, "Invalid status.");
        var app = await Owned(userId, id, ct);
        if (app is null) return (false, "Application not found.");
        var allowed = app.Status is ApplicationStatus.Applied or ApplicationStatus.Interview or ApplicationStatus.Offer
                      || (status == ApplicationStatus.Rejected && app.Status is ApplicationStatus.PendingApproval or ApplicationStatus.ReadyToApply or ApplicationStatus.Failed);
        if (!allowed) return (false, "That status change is not allowed from the current state.");
        if (app.ExternalReference == SendingMarker && app.Status == ApplicationStatus.ReadyToApply) return (false, "This application is being sent.");

        app.Status = status;
        await LogAsync(app.Id, "StatusChanged", $"Set to {status} by the user.", ct, save: false);
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    // ---------------------------------------------------------------- helpers

    private Task<JobApplication?> Owned(string userId, int id, CancellationToken ct) =>
        db.JobApplications.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct);

    private async Task LogAsync(int applicationId, string action, string? details, CancellationToken ct, bool save = true)
    {
        db.ApplicationLogs.Add(new ApplicationLog { JobApplicationId = applicationId, Action = action, Details = Truncate(details, 4000) });
        if (save) await db.SaveChangesAsync(ct);
    }

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
