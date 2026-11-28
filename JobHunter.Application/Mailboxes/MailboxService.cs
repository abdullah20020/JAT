using JobHunter.Application.Abstractions;
using JobHunter.Application.Applications;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Mailboxes;

/// <summary>User-facing settings for the LinkedIn alert mailbox. Database only: never connects to the mailbox.</summary>
public class MailboxService(IAppDbContext db, ISecretProtector protector)
{
    public Task<UserMailbox?> GetAsync(string userId, CancellationToken ct = default) =>
        db.UserMailboxes.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == userId, ct);

    public async Task<(bool Ok, string? Error)> SaveAsync(
        string userId, string? providerKey, string? username, string? appPassword, bool enabled, CancellationToken ct = default)
    {
        var provider = MailProviders.Find(providerKey);
        if (provider is null) return (false, "Choose one of the supported mail providers.");
        username = username?.Trim();
        if (!RecruitmentEmailExtractor.IsValidFormat(username)) return (false, "Enter the email address of the mailbox.");

        // Providers display app passwords in groups ("abcd efgh ijkl mnop"); spaces are not part of the password.
        var password = appPassword?.Replace(" ", "").Trim();
        if (password is { Length: > 200 }) return (false, "The password is too long.");

        var box = await db.UserMailboxes.FirstOrDefaultAsync(m => m.UserId == userId, ct);
        if (box is null)
        {
            if (string.IsNullOrEmpty(password)) return (false, "Enter the app password.");
            box = new UserMailbox { UserId = userId };
            db.UserMailboxes.Add(box);
        }

        box.Provider = provider.Key;
        box.Host = provider.Host;
        box.Port = provider.Port;
        box.Username = username!;
        box.Folder = "INBOX";
        box.IsEnabled = enabled;
        if (!string.IsNullOrEmpty(password)) box.EncryptedPassword = protector.Protect(password);

        // Any change gets a fresh start and an early first check.
        box.ConsecutiveFailures = 0;
        box.LastError = null;
        box.LastCheckedAt = null;
        await db.SaveChangesAsync(ct);
        return (true, null);
    }

    /// <summary>Deletes the stored connection, including the encrypted password.</summary>
    public async Task<bool> RemoveAsync(string userId, CancellationToken ct = default)
    {
        var box = await db.UserMailboxes.FirstOrDefaultAsync(m => m.UserId == userId, ct);
        if (box is null) return false;
        db.UserMailboxes.Remove(box);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
