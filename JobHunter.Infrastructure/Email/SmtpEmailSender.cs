using JobHunter.Application.Applications;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace JobHunter.Infrastructure.Email;

public class SmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    /// <summary>StartTls (587), SslOnConnect (465) or None (local test servers only).</summary>
    public string Security { get; set; } = "StartTls";
    public string User { get; set; } = "";
    public string Password { get; set; } = "";   // keep in user-secrets / environment, never in source control
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "JobHunter";
}

/// <summary>SMTP sender. Never logs recipients, bodies or credentials.</summary>
public class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    private readonly SmtpOptions _o = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_o.Host) && !string.IsNullOrWhiteSpace(_o.FromAddress);

    public async Task<string?> SendAsync(EmailMessage m, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("The email provider is not configured.");

        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(_o.FromName, _o.FromAddress));
        msg.To.Add(MailboxAddress.Parse(m.To));
        if (!string.IsNullOrWhiteSpace(m.ReplyTo))
            msg.ReplyTo.Add(new MailboxAddress(m.ReplyToName ?? m.ReplyTo, m.ReplyTo));
        msg.Subject = m.Subject;

        var builder = new BodyBuilder { TextBody = m.Body };
        if (m.Attachment is { } a)
            builder.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType), ct);
        msg.Body = builder.ToMessageBody();

        var security = _o.Security.ToLowerInvariant() switch
        {
            "sslonconnect" => SecureSocketOptions.SslOnConnect,
            "none" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls
        };

        using var client = new SmtpClient { Timeout = 30_000 };
        await client.ConnectAsync(_o.Host, _o.Port, security, ct);
        if (!string.IsNullOrWhiteSpace(_o.User)) await client.AuthenticateAsync(_o.User, _o.Password, ct);
        await client.SendAsync(msg, ct);
        await client.DisconnectAsync(true, ct);
        return msg.MessageId;
    }
}
