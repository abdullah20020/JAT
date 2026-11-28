using JobHunter.Application.Jobs;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Jobs;

public class LinkedInAlertsOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "imap.gmail.com";
    public int Port { get; set; } = 993;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";     // an app password, kept in user-secrets
    public string Folder { get; set; } = "INBOX";
    public int LookbackDays { get; set; } = 7;
    public int MaxMessages { get; set; } = 50;
}

/// <summary>
/// Reads the user's own LinkedIn job-alert emails over IMAP (read-only: nothing is marked as read, moved or deleted).
/// Only messages sent from a linkedin.com address are looked at. No LinkedIn login, no scraping, no stored LinkedIn credentials.
/// Alerts are already filtered by what the user configured on LinkedIn, so no extra title filter is applied.
/// </summary>
public class LinkedInAlertsJobSource(
    IOptions<LinkedInAlertsOptions> options, IMemoryCache cache, ILogger<LinkedInAlertsJobSource> logger) : IJobSource
{
    private readonly LinkedInAlertsOptions _o = options.Value;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(4);

    public string Name => LinkedInAlertParser.SourceName;

    private bool IsConfigured => _o.Enabled && !string.IsNullOrWhiteSpace(_o.Host) &&
                                 !string.IsNullOrWhiteSpace(_o.User) && !string.IsNullOrWhiteSpace(_o.Password);

    public async Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria criteria, CancellationToken ct = default)
    {
        if (!IsConfigured) return Array.Empty<JobDto>();

        // One mailbox read serves every search profile in this discovery run.
        var jobs = await cache.GetOrCreateAsync("linkedin-alerts", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            return await ReadAlertsAsync(ct);
        });
        var excluded = criteria.ExcludedKeywords;
        return (jobs ?? new()).Where(j => !excluded.Any(k => j.Title.Contains(k, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public Task<JobDto?> GetDetailsAsync(string externalId, CancellationToken ct = default) => Task.FromResult<JobDto?>(null);

    private async Task<List<JobDto>> ReadAlertsAsync(CancellationToken ct)
    {
        var all = new Dictionary<string, JobDto>();
        using var client = new ImapClient { Timeout = 30_000 };
        await client.ConnectAsync(_o.Host, _o.Port, _o.Port == 143 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect, ct);
        await client.AuthenticateAsync(_o.User, _o.Password, ct);

        var folder = string.Equals(_o.Folder, "INBOX", StringComparison.OrdinalIgnoreCase)
            ? client.Inbox : await client.GetFolderAsync(_o.Folder, ct);
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);

        var since = DateTime.UtcNow.AddDays(-Math.Max(1, _o.LookbackDays));
        var ids = await folder.SearchAsync(SearchQuery.DeliveredAfter(since).And(SearchQuery.FromContains("linkedin.com")), ct);

        foreach (var uid in ids.Reverse().Take(Math.Max(1, _o.MaxMessages)))
        {
            ct.ThrowIfCancellationRequested();
            var msg = await folder.GetMessageAsync(uid, ct);
            // The search is a substring match: make sure the sender really is linkedin.com.
            if (!msg.From.Mailboxes.Any(m => m.Domain.Equals("linkedin.com", StringComparison.OrdinalIgnoreCase) ||
                                             m.Domain.EndsWith(".linkedin.com", StringComparison.OrdinalIgnoreCase))) continue;
            foreach (var job in LinkedInAlertParser.Parse(msg.HtmlBody ?? ""))
                all.TryAdd(job.ExternalId!, job with { PublishedAt = msg.Date.UtcDateTime });
        }

        await client.DisconnectAsync(true, ct);
        logger.LogInformation("LinkedIn alerts read: {Messages} messages, {Jobs} jobs", ids.Count, all.Count);
        return all.Values.ToList();
    }
}
