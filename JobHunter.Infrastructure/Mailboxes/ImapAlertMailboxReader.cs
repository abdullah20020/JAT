using System.Net.Sockets;
using JobHunter.Application.Jobs;
using JobHunter.Application.Mailboxes;
using JobHunter.Infrastructure.Jobs;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace JobHunter.Infrastructure.Mailboxes;

/// <summary>
/// Reads job-alert emails (LinkedIn, Indeed, Bayt, Wuzzuf) from a user's mailbox over IMAP. Read-only: nothing is marked
/// as read, moved or deleted. Only messages whose sender is one of those sites are opened. Nothing from the mailbox is logged.
/// </summary>
public class ImapAlertMailboxReader(ILogger<ImapAlertMailboxReader> logger) : IAlertMailboxReader
{
    private const int MaxMessages = 50;

    public async Task<IReadOnlyList<JobDto>> ReadAsync(MailboxCredentials c, CancellationToken ct = default)
    {
        // Only the fixed provider list may be contacted (defence in depth; the UI already restricts this).
        var provider = MailProviders.All.FirstOrDefault(p => p.Host.Equals(c.Host, StringComparison.OrdinalIgnoreCase) && p.Port == c.Port)
            ?? throw new MailboxException("This mail provider is not supported.");

        var all = new Dictionary<string, JobDto>();
        try
        {
            using var client = new ImapClient { Timeout = 30_000 };
            await client.ConnectAsync(provider.Host, provider.Port, SecureSocketOptions.SslOnConnect, ct);
            await client.AuthenticateAsync(c.User, c.Password, ct);

            var folder = client.Inbox;
            await folder.OpenAsync(FolderAccess.ReadOnly, ct);

            var since = DateTime.UtcNow.AddDays(-Math.Max(1, c.LookbackDays));
            SearchQuery senders = SearchQuery.FromContains(JobAlertParser.SenderDomains[0]);
            foreach (var d in JobAlertParser.SenderDomains.Skip(1)) senders = senders.Or(SearchQuery.FromContains(d));
            var ids = await folder.SearchAsync(SearchQuery.DeliveredAfter(since).And(senders), ct);

            foreach (var uid in ids.Reverse().Take(MaxMessages))
            {
                ct.ThrowIfCancellationRequested();
                var msg = await folder.GetMessageAsync(uid, ct);
                // The server-side search is a substring match: verify the real sender domain.
                if (!msg.From.Mailboxes.Any(m => JobAlertParser.SenderDomains.Any(d =>
                        m.Domain.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                        m.Domain.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))) continue;
                foreach (var job in JobAlertParser.Parse(msg.HtmlBody ?? ""))
                    all.TryAdd(job.ExternalId!, job with { PublishedAt = msg.Date.UtcDateTime });
            }
            await client.DisconnectAsync(true, ct);
        }
        catch (AuthenticationException)
        {
            throw new MailboxException("Login failed. Check the email address and use an app password, not your normal password.");
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or ServiceNotConnectedException or SslHandshakeException or ProtocolException)
        {
            throw new MailboxException("Could not connect to the mail server. It will be retried.");
        }
        logger.LogInformation("Mailbox read: {Jobs} alert jobs", all.Count);
        return all.Values.ToList();
    }
}
