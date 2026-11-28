using Hangfire;
using JobHunter.Application.Applications;

namespace JobHunter.Infrastructure.BackgroundJobs;

/// <summary>Creates drafts for matches that reached the user's threshold. Enqueued after matching.</summary>
public class ApplicationPrepJob(IJobApplicationService applications)
{
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = new[] { 60, 300 })]
    public Task RunAsync(CancellationToken ct) => applications.PrepareApplicationsAsync(ct);
}

/// <summary>
/// Sends one approved email application. No automatic retries: a retry after a timeout could send the same
/// email twice. Failures are recorded on the application and the user can retry explicitly.
/// </summary>
public class SendApplicationJob(IJobApplicationService applications)
{
    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(int applicationId, CancellationToken ct) => applications.SendAsync(applicationId, ct);
}

public class HangfireSendQueue(IBackgroundJobClient jobs) : IApplicationSendQueue
{
    public void Enqueue(int applicationId) =>
        jobs.Enqueue<SendApplicationJob>(j => j.RunAsync(applicationId, CancellationToken.None));
}

public class DisabledSendQueue : IApplicationSendQueue
{
    public void Enqueue(int applicationId) =>
        throw new InvalidOperationException("Background processing is disabled (BackgroundJobs:Enabled=false).");
}
