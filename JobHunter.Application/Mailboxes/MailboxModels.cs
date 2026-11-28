using JobHunter.Application.Jobs;

namespace JobHunter.Application.Mailboxes;

public record MailboxCredentials(string Host, int Port, string User, string Password, string Folder, int LookbackDays);

/// <summary>Thrown by a reader with a message that is safe to show to the user (never contains credentials).</summary>
public class MailboxException(string userMessage) : Exception(userMessage);

public interface IAlertMailboxReader
{
    /// <summary>Reads LinkedIn alert emails (read-only) and returns the jobs found in them.</summary>
    Task<IReadOnlyList<JobDto>> ReadAsync(MailboxCredentials credentials, CancellationToken ct = default);
}

public interface ISecretProtector
{
    string Protect(string plain);
    /// <summary>Returns null when the value cannot be decrypted (for example the keys were lost).</summary>
    string? Unprotect(string protectedValue);
}

public record MailProvider(string Key, string Name, string Host, int Port, string Help);

/// <summary>
/// Providers are a fixed list on purpose: letting users type any host would let them make the server connect to
/// arbitrary addresses. Microsoft personal/365 mailboxes need OAuth, which is not supported.
/// </summary>
public static class MailProviders
{
    public static readonly IReadOnlyList<MailProvider> All = new[]
    {
        new MailProvider("gmail", "Gmail", "imap.gmail.com", 993,
            "Turn on 2-Step Verification, then create an App password (Google Account > Security > App passwords)."),
        new MailProvider("yahoo", "Yahoo Mail", "imap.mail.yahoo.com", 993,
            "Create an App password (Account security > Generate app password)."),
        new MailProvider("icloud", "iCloud Mail", "imap.mail.me.com", 993,
            "Create an app-specific password at appleid.apple.com."),
        new MailProvider("zoho", "Zoho Mail", "imap.zoho.com", 993,
            "Create an application-specific password in Zoho Accounts > Security.")
    };

    public static MailProvider? Find(string? key) =>
        All.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}
