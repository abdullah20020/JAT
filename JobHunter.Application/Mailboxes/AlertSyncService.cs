using JobHunter.Application.Abstractions;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Mailboxes;

public record AlertSyncSummary(int Mailboxes, int Jobs, int Failures);

/// <summary>
/// Reads each enabled user mailbox for LinkedIn alert emails, stores the jobs and links them to that user
/// so they are scored for them. A broken mailbox never affects the others and is switched off after repeated failures.
/// </summary>
public class AlertSyncService(
    IAppDbContext db,
    IAlertMailboxReader reader,
    ISecretProtector protector,
    JobIngestionService ingestion,
    ILogger<AlertSyncService> logger)
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(15);
    public const int MaxFailures = 5;
    public const int LookbackDays = 7;

    public async Task<AlertSyncSummary> SyncAllAsync(CancellationToken ct = default)
    {
        var due = DateTime.UtcNow - MinInterval;
        var boxes = await db.UserMailboxes
            .Where(m => m.IsEnabled && !db.Users.Any(u => u.Id == m.UserId && !u.SearchEnabled) && (m.LastCheckedAt == null || m.LastCheckedAt < due)).ToListAsync(ct);

        int jobs = 0, failures = 0;
        foreach (var box in boxes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                jobs += await SyncOneAsync(box, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures++;
                box.ConsecutiveFailures++;
                box.LastError = ex is MailboxException ? ex.Message : "Could not read the mailbox. It will be retried.";
                if (box.ConsecutiveFailures >= MaxFailures)
                {
                    box.IsEnabled = false;   // stop hammering a broken login (providers may lock the account)
                    box.LastError += " Syncing was switched off after repeated failures; fix the settings and enable it again.";
                }
                // Log the type only: messages from mail libraries can contain addresses.
                logger.LogWarning("Mailbox sync failed for user {UserId} ({ErrorType}, failure {N})", box.UserId, ex.GetType().Name, box.ConsecutiveFailures);
            }
            box.LastCheckedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        logger.LogInformation("Alert sync finished: {Mailboxes} mailboxes, {Jobs} jobs, {Failures} failures", boxes.Count, jobs, failures);
        return new AlertSyncSummary(boxes.Count, jobs, failures);
    }

    private async Task<int> SyncOneAsync(UserMailbox box, CancellationToken ct)
    {
        var password = protector.Unprotect(box.EncryptedPassword);
        if (password is null) throw new MailboxException("The saved password could not be read. Enter the app password again.");

        var found = await reader.ReadAsync(
            new MailboxCredentials(box.Host, box.Port, box.Username, password, box.Folder, LookbackDays), ct);

        await ingestion.IngestAsync(found, ct);
        var ids = await ingestion.FindIdsAsync(found, ct);
        await AddLeadsAsync(box.UserId, ids, "LinkedInAlert", ct);

        box.LastJobCount = found.Count;
        box.LastSuccessAt = DateTime.UtcNow;
        box.LastError = null;
        box.ConsecutiveFailures = 0;
        return found.Count;
    }

    private async Task AddLeadsAsync(string userId, IReadOnlyCollection<int> jobIds, string origin, CancellationToken ct)
    {
        if (jobIds.Count == 0) return;
        var existing = await db.UserJobLeads.Where(l => l.UserId == userId && jobIds.Contains(l.JobId))
            .Select(l => l.JobId).ToListAsync(ct);
        foreach (var id in jobIds.Except(existing).Distinct())
            db.UserJobLeads.Add(new UserJobLead { UserId = userId, JobId = id, Origin = origin });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            foreach (var e in db.UserJobLeads.Local.Where(l => l.Id == 0).ToList()) db.UserJobLeads.Entry(e).State = EntityState.Detached;
        }
    }
}
