using Hangfire;
using JobHunter.Application.Matching;

namespace JobHunter.Infrastructure.BackgroundJobs;

/// <summary>Scores newly discovered jobs for every user. Enqueued after each discovery run; also safe to run alone.</summary>
public class MatchingJob(MatchRunService matching, IBackgroundJobClient jobs)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = new[] { 60, 300 })]
    public async Task RunAsync(CancellationToken ct)
    {
        await matching.RunAsync(ct);
        jobs.Enqueue<ApplicationPrepJob>(j => j.RunAsync(CancellationToken.None));
    }
}
