namespace JobHunter.Application.Applications;

public record EmailAttachment(string FileName, string ContentType, Stream Content);

public record EmailMessage(
    string To, string Subject, string Body, string? ReplyTo, string? ReplyToName, EmailAttachment? Attachment);

public interface IEmailSender
{
    bool IsConfigured { get; }
    /// <summary>Sends the message and returns the provider's message id (if any). Throws on failure.</summary>
    Task<string?> SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <summary>Hands an approved application to the background worker. Sending never happens in a web request.</summary>
public interface IApplicationSendQueue
{
    void Enqueue(int applicationId);
}
