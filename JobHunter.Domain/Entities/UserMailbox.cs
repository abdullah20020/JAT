namespace JobHunter.Domain.Entities;

/// <summary>A user's own mailbox, read (read-only) for their LinkedIn job-alert emails.</summary>
public class UserMailbox
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public string Provider { get; set; } = default!;
    public string Host { get; set; } = default!;
    public int Port { get; set; } = 993;
    public string Username { get; set; } = default!;
    /// <summary>Protected with ASP.NET Core Data Protection. Never stored or logged in clear text.</summary>
    public string EncryptedPassword { get; set; } = default!;
    public string Folder { get; set; } = "INBOX";
    public bool IsEnabled { get; set; } = true;
    public DateTime? LastCheckedAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public int LastJobCount { get; set; }
    public string? LastError { get; set; }
    public int ConsecutiveFailures { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = default!;
}
