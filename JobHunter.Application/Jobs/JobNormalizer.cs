using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using JobHunter.Domain.Enums;

namespace JobHunter.Application.Jobs;

public static partial class JobNormalizer
{
    public const int MaxDescription = 20_000;

    [GeneratedRegex("<(script|style)[^>]*>.*?</\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyle();
    [GeneratedRegex("<(br|/p|/div|/li|/h[1-6])\\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();
    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
    [GeneratedRegex("[ \\t\\u00a0]+")]
    private static partial Regex Spaces();
    [GeneratedRegex("\\s*\\n\\s*(\\n\\s*)+")]
    private static partial Regex BlankLines();

    /// <summary>Cleans a DTO from any source: plain-text description, trimmed fields, inferred work mode/type.</summary>
    public static JobDto Normalize(JobDto j)
    {
        var description = HtmlToText(j.Description);
        var title = Clip(Collapse(j.Title), 300) ?? "";
        var location = Clip(Collapse(j.Location), 200);
        var haystack = $"{title} {location} {description}";

        return j with
        {
            Source = j.Source.Trim(),
            ExternalId = string.IsNullOrWhiteSpace(j.ExternalId) ? null : Clip(j.ExternalId.Trim(), 200),
            Title = title,
            CompanyName = Clip(Collapse(j.CompanyName), 200),
            Location = location,
            Description = Clip(description, MaxDescription),
            JobUrl = SafeUrl(j.JobUrl),
            WorkMode = j.WorkMode != WorkMode.Any ? j.WorkMode : InferWorkMode(title + " " + location, haystack),
            EmploymentType = j.EmploymentType != EmploymentType.Unknown ? j.EmploymentType : InferEmploymentType(title, haystack),
            PublishedAt = j.PublishedAt?.ToUniversalTime()
        };
    }

    public static string HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        // Some boards (e.g. Greenhouse) return HTML that is itself entity-escaped.
        var s = html.Contains("&lt;", StringComparison.Ordinal) ? WebUtility.HtmlDecode(html) : html;
        s = ScriptStyle().Replace(s, " ");
        s = BlockEnd().Replace(s, "\n");
        s = Tags().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = Spaces().Replace(s, " ");
        s = BlankLines().Replace(s, "\n\n");
        return s.Trim();
    }

    /// <summary>SHA-256 over normalized title|company|location. Stable fallback key when there is no external id.</summary>
    public static string ContentHash(JobDto j)
    {
        static string N(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^\\p{L}\\p{N}]+", " ").Trim();
        var key = $"{N(j.Source)}|{N(j.Title)}|{N(j.CompanyName)}|{N(j.Location)}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private static WorkMode InferWorkMode(string titleAndLocation, string all)
    {
        var t = titleAndLocation.ToLowerInvariant();
        var a = all.ToLowerInvariant();
        if (t.Contains("hybrid") || a.Contains("hybrid")) return WorkMode.Hybrid;
        if (t.Contains("remote") || a.Contains("fully remote") || a.Contains("remote-first") || a.Contains("work from home")) return WorkMode.Remote;
        if (a.Contains("on-site") || a.Contains("onsite") || a.Contains("on site")) return WorkMode.OnSite;
        return WorkMode.Any;
    }

    private static EmploymentType InferEmploymentType(string title, string all)
    {
        var t = title.ToLowerInvariant();
        var a = all.ToLowerInvariant();
        if (t.Contains("intern")) return EmploymentType.Internship;
        if (t.Contains("contract") || a.Contains("fixed-term") || a.Contains("freelance")) return EmploymentType.Contract;
        if (a.Contains("part-time") || a.Contains("part time")) return EmploymentType.PartTime;
        if (a.Contains("full-time") || a.Contains("full time")) return EmploymentType.FullTime;
        return EmploymentType.Unknown;
    }

    private static string? SafeUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http")
            ? Clip(u.ToString(), 1000) : null;

    private static string? Collapse(string? s) => string.IsNullOrWhiteSpace(s) ? null : Spaces().Replace(s, " ").Trim();
    private static string? Clip(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
