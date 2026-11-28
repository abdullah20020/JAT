using System.Text.RegularExpressions;

namespace JobHunter.Application.Applications;

/// <summary>
/// Finds an application email that is explicitly written in the posting. It never guesses or builds addresses,
/// skips addresses that are clearly not for applicants, and refuses to pick when the choice is ambiguous.
/// </summary>
public static partial class RecruitmentEmailExtractor
{
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,24}")]
    private static partial Regex EmailPattern();

    private static readonly string[] BlockedLocalParts =
    {
        "noreply", "no-reply", "donotreply", "do-not-reply", "privacy", "gdpr", "dpo", "legal", "abuse", "security",
        "press", "media", "unsubscribe", "compliance", "accessibility", "billing", "sales", "postmaster", "webmaster"
    };

    private static readonly string[] PreferredLocalParts =
        { "jobs", "job", "career", "careers", "recruit", "recruiting", "recruitment", "recruiter", "hr", "talent", "hiring", "apply", "applications" };

    private static readonly string[] BlockedDomains = { "example.com", "example.org", "test.com", "sentry.io", "localhost" };

    public static string? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var found = EmailPattern().Matches(text).Select(m => m.Value.TrimEnd('.').ToLowerInvariant())
            .Distinct().Where(IsAcceptable).ToList();
        if (found.Count == 0) return null;
        if (found.Count == 1) return found[0];

        var preferred = found.Where(e => PreferredLocalParts.Contains(e.Split('@')[0])).ToList();
        return preferred.Count == 1 ? preferred[0] : null; // ambiguous: do not guess
    }

    public static bool IsValidFormat(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 256 && EmailPattern().Match(email) is { Success: true } m && m.Value == email;

    private static bool IsAcceptable(string email)
    {
        var parts = email.Split('@');
        if (parts.Length != 2) return false;
        var local = parts[0];
        if (BlockedLocalParts.Any(b => local.Contains(b))) return false;
        if (BlockedDomains.Contains(parts[1])) return false;
        // image/asset names such as logo@2x.png are not addresses
        return !Regex.IsMatch(parts[1], @"\.(png|jpe?g|gif|svg|webp)$");
    }
}
