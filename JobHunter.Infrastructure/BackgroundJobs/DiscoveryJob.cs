using Hangfire;
using JobHunter.Application.Jobs;
using Microsoft.Extensions.Logging;

namespace JobHunter.Infrastructure.BackgroundJobs;

/// <summary>
/// Recurring discovery worker.
/// - DisableConcurrentExecution uses a SQL distributed lock, so several workers/instances never run it at once.
/// - AutomaticRetry re-runs it with back-off when every source failed (e.g. network outage).
/// - The work itself is idempotent: ingestion skips jobs that are already stored.
/// </summary>
public class DiscoveryJob(JobDiscoveryService discovery, IBackgroundJobClient jobs, ILogger<DiscoveryJob> logger)
{
    public const string RecurringJobId = "job-discovery";

    [DisableConcurrentExecution(timeoutInSeconds: 240)]
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = new[] { 30, 120 }, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public async Task RunAsync(CancellationToken ct)
    {
        var summary = await discovery.DiscoverAsync(ct);

        if (summary.AllSourcesFailed)
        {
            logger.LogError("Discovery failed: all {Failed} source runs failed and nothing was fetched", summary.FailedSources);
            throw new InvalidOperationException("All job sources failed."); // lets Hangfire retry
        }

        // Next: user LinkedIn-alert mailboxes, then matching (both idempotent).
        jobs.Enqueue<AlertSyncJob>(j => j.RunAsync(CancellationToken.None));   // reads user mailboxes, then runs matching
    }
}
