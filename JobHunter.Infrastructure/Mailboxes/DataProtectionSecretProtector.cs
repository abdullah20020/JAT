using System.Security.Cryptography;
using JobHunter.Application.Mailboxes;
using Microsoft.AspNetCore.DataProtection;

namespace JobHunter.Infrastructure.Mailboxes;

/// <summary>Encrypts stored credentials with ASP.NET Core Data Protection.</summary>
public class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private readonly IDataProtector _p = provider.CreateProtector("JobHunter.Mailbox.v1");

    public string Protect(string plain) => _p.Protect(plain);

    public string? Unprotect(string protectedValue)
    {
        try { return _p.Unprotect(protectedValue); }
        catch (CryptographicException) { return null; }
    }
}
