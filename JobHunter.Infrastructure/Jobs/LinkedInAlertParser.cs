using System.Text.RegularExpressions;
using HtmlAgilityPack;
using JobHunter.Application.Jobs;

namespace JobHunter.Infrastructure.Jobs;

/// <summary>
/// Reads the job cards out of a LinkedIn "job alert" email body. LinkedIn changes the layout from time to time, so the
/// parser keys on the stable part (links to /jobs/view/{id}) and treats title, company and location as best-effort.
/// It only reads text the user's own alert email already contains; it never opens a link.
/// </summary>
public static partial class LinkedInAlertParser
{
    public const string SourceName = "LinkedIn";

    [GeneratedRegex(@"^(?:https?://)?(?:[\w-]+\.)?linkedin\.com/(?:comm/)?jobs/view/(?:[^/?#]*-)?(\d{6,})", RegexOptions.IgnoreCase)]
    private static partial Regex JobLink();

    private static readonly string[] NoiseFragments =
    {
        "easy apply", "applicant", "ago", "connection", "alumni", "actively recruiting", "view job", "see all",
        "promoted", "apply now", "school", "response", "reposted", "hiring", "new jobs", "unsubscribe", "salary", "$"
    };

    public static List<JobDto> Parse(string html)
    {
        var jobs = new Dictionary<string, JobDto>();
        if (string.IsNullOrWhiteSpace(html)) return new();

        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var anchors = doc.DocumentNode.SelectNodes("//a[@href]");
        if (anchors is null) return new();

        // Several anchors can point at the same job (image, title, button). Keep the one with the longest real text.
        var best = new Dictionary<string, (HtmlNode Node, string Text)>();
        foreach (var a in anchors)
        {
            var m = JobLink().Match(HtmlEntity.DeEntitize(a.GetAttributeValue("href", "")));
            if (!m.Success) continue;
            var text = Clean(a.InnerText);
            if (text.Length < 3 || IsButtonText(text)) continue;
            var id = m.Groups[1].Value;
            if (!best.TryGetValue(id, out var cur) || text.Length > cur.Text.Length) best[id] = (a, text);
        }

        foreach (var (id, (node, title)) in best)
        {
            var (company, location) = ReadCompanyAndLocation(node, title);
            jobs[id] = new JobDto
            {
                Source = SourceName,
                ExternalId = $"li:{id}",
                Title = title.Length > 300 ? title[..300] : title,
                CompanyName = company,
                Location = location,
                JobUrl = $"https://www.linkedin.com/jobs/view/{id}",   // tracking parameters dropped
                PublishedAt = DateTime.UtcNow
            };
        }
        return jobs.Values.ToList();
    }

    private static (string? Company, string? Location) ReadCompanyAndLocation(HtmlNode anchor, string title)
    {
        // Walk up to the card (a table cell or block) and read the text lines that follow the title.
        var card = anchor;
        for (var i = 0; i < 4 && card.ParentNode is { } p; i++)
        {
            card = p;
            if (Lines(card).Count(l => !l.Equals(title, StringComparison.OrdinalIgnoreCase)) >= 2) break;
        }

        var lines = Lines(card)
            .Where(l => !l.Equals(title, StringComparison.OrdinalIgnoreCase) && l.Length is >= 2 and <= 120)
            .Where(l => !NoiseFragments.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Take(3).ToList();
        if (lines.Count == 0) return (null, null);

        // "Company · Location" on one line, or two separate lines.
        var first = lines[0];
        foreach (var sep in new[] { " · ", " • ", " - " })
        {
            var idx = first.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0) return (first[..idx].Trim(), first[(idx + sep.Length)..].Trim());
        }
        return (first, lines.Count > 1 ? lines[1] : null);
    }

    private static List<string> Lines(HtmlNode node)
    {
        var text = HtmlEntity.DeEntitize(Regex.Replace(node.InnerHtml, @"<(br|/p|/div|/td|/tr|/h\d|/li)[^>]*>", "\n", RegexOptions.IgnoreCase));
        text = Regex.Replace(text, "<[^>]+>", " ");
        return text.Split('\n').Select(Clean).Where(l => l.Length > 0).ToList();
    }

    private static bool IsButtonText(string text) =>
        text.Equals("view job", StringComparison.OrdinalIgnoreCase) || text.Equals("apply", StringComparison.OrdinalIgnoreCase) ||
        text.StartsWith("see all", StringComparison.OrdinalIgnoreCase) || text.StartsWith("view ", StringComparison.OrdinalIgnoreCase) ||
        text.StartsWith("apply ", StringComparison.OrdinalIgnoreCase);

    private static string Clean(string s) => Regex.Replace(HtmlEntity.DeEntitize(s).Replace(' ', ' '), @"\s+", " ").Trim();
}
