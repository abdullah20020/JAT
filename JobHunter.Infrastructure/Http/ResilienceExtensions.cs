using System.Threading.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace JobHunter.Infrastructure.Http;

/// <summary>How patient to be with one outside provider.</summary>
public record ProviderPolicy(
    TimeSpan AttemptTimeout, TimeSpan TotalTimeout, int Retries, TimeSpan RetryDelay, int? RequestsPerMinute = null)
{
    /// <summary>Slow, expensive calls (LLMs): long timeout, few retries, tight request budget.</summary>
    public static ProviderPolicy Llm(int requestsPerMinute) =>
        new(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(200), 2, TimeSpan.FromSeconds(2), requestsPerMinute);

    /// <summary>Job and search APIs.</summary>
    public static ProviderPolicy Api(int? requestsPerMinute = null) =>
        new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(90), 2, TimeSpan.FromSeconds(1), requestsPerMinute);
}

/// <summary>Spaces out requests to one provider so a busy discovery cycle cannot exceed its quota.</summary>
public sealed class OutboundRateLimitHandler(RateLimiter limiter) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var lease = await limiter.AcquireAsync(1, ct);
        if (!lease.IsAcquired) throw new HttpRequestException("The outbound request budget for this provider is used up.");
        return await base.SendAsync(request, ct);
    }
}

public static class ResilienceExtensions
{
    /// <summary>
    /// Adds, in this order from the outside in: retry with exponential back-off and jitter (429, 5xx, timeouts, network errors),
    /// a circuit breaker so a dead provider is not hammered, per-attempt and total timeouts, and an optional
    /// requests-per-minute budget applied to every attempt.
    /// </summary>
    public static IHttpClientBuilder AddProviderResilience(this IHttpClientBuilder builder, ProviderPolicy policy)
    {
        builder.AddStandardResilienceHandler(o =>
        {
            o.AttemptTimeout.Timeout = policy.AttemptTimeout;
            o.TotalRequestTimeout.Timeout = policy.TotalTimeout;
            o.Retry.MaxRetryAttempts = policy.Retries;
            o.Retry.Delay = policy.RetryDelay;
            o.Retry.BackoffType = Polly.DelayBackoffType.Exponential;
            o.Retry.UseJitter = true;
            // The breaker's sampling window must be at least twice the attempt timeout (library rule).
            o.CircuitBreaker.SamplingDuration = TimeSpan.FromTicks(Math.Max(policy.AttemptTimeout.Ticks * 2, TimeSpan.FromSeconds(30).Ticks));
            o.CircuitBreaker.MinimumThroughput = 5;
            o.CircuitBreaker.FailureRatio = 0.7;
            o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
        });

        if (policy.RequestsPerMinute is > 0 and var rpm)
        {
            var limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = Math.Max(1, rpm),
                TokensPerPeriod = Math.Max(1, rpm),
                ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                QueueLimit = 200,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            });
            builder.AddHttpMessageHandler(() => new OutboundRateLimitHandler(limiter));
        }
        return builder;
    }
}
