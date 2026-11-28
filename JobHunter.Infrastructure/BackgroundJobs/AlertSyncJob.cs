using Hangfire;
using JobHunter.Application.Mailboxes;

namespace JobHunter.Infrastructure.BackgroundJobs;

/// <summary>Reads every user's LinkedIn alert mailbox, then triggers matching. Enqueued after each discovery run.</summary>
public class AlertSyncJob(AlertSyncService sync, IBackgroundJobClient jobs)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 0)]   // failures are recorded per mailbox; the next cycle tries again
    public async Task RunAsync(CancellationToken ct)
    {
        await sync.SyncAllAsync(ct);
        jobs.Enqueue<MatchingJob>(m => m.RunAsync(CancellationToken.None));
    }
}
