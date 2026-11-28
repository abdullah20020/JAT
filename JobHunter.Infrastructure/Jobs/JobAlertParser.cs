using System.Text.RegularExpressions;
using HtmlAgilityPack;
using JobHunter.Application.Jobs;

namespace JobHunter.Infrastructure.Jobs;

/// <summary>
/// Reads the job cards out of a job-alert email (LinkedIn, Indeed, Bayt, Wuzzuf). Each site's alert emails link to
/// a job page whose id is stable, so the parser keys on those links and treats title, company and location as
/// best-effort text found around them. Layouts change from time to time; unknown layouts simply produce no jobs.
/// It only reads the email body; it never opens a link.
/// </summary>
public static partial class JobAlertParser
{
    /// <summary>Domains whose alert emails are read. A sender must be one of these (or a subdomain).</summary>
    public static readonly string[] SenderDomains = { "linkedin.com", "indeed.com", "bayt.com", "wuzzuf.net" };

    private record Site(string Source, string Prefix, Regex Link, Func<Match, string> Canonical, int IdGroup);

    private static readonly Site[] Sites =
    {
        new("LinkedIn", "li",
            new Regex(@"^(?:https?://)?(?:[\w-]+\.)?linkedin\.com/(?:comm/)?jobs/view/(?:[^/?#]*-)?(\d{6,})", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            m => $"https://www.linkedin.com/jobs/view/{m.Groups[1].Value}", 1),

        // Indeed links carry the job key in "jk"; the host keeps the country site (ae.indeed.com, eg.indeed.com...).
        new("Indeed", "in",
            new Regex(@"^(?:https?://)?((?:[\w-]+\.)?indeed\.[a-z.]{2,10})/(?:rc/clk|m/viewjob|viewjob|pagead/clk)[^\s]*?[?&;]jk=([0-9a-f]{16})", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            m => $"https://{m.Groups[1].Value}/viewjob?jk={m.Groups[2].Value}", 2),

        new("Bayt", "by",
            new Regex(@"^(?:https?://)?(?:[\w-]+\.)?bayt\.com(/(?:en|ar)/[a-z-]+/jobs/[^/?#]*?-(\d{5,}))/?", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            m => $"https://www.bayt.com{m.Groups[1].Value}/", 2),

        new("Wuzzuf", "wz",
            new Regex(@"^(?:https?://)?(?:[\w-]+\.)?wuzzuf\.net(/jobs/p/([A-Za-z0-9]+)(?:-[^/?#]*)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            m => $"https://wuzzuf.net{m.Groups[1].Value}", 2)
    };

    private static readonly string[] NoiseFragments =
    {
        "easy apply", "applicant", "ago", "connection", "alumni", "actively recruiting", "view job", "see all",
        "promoted", "apply now", "school", "response", "reposted", "hiring", "new jobs", "unsubscribe", "salary", "$",
        "view all", "manage", "alert", "posted", "sponsored", "save job"
    };

    public static List<JobDto> Parse(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return new();
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var anchors = doc.DocumentNode.SelectNodes("//a[@href]");
        if (anchors is null) return new();

        // Several anchors can point at the same job (image, title, button). Keep the one with the longest real text.
        var best = new Dictionary<string, (Site Site, string Id, string Url, HtmlNode Node, string Text)>();
        foreach (var a in anchors)
        {
            var href = HtmlEntity.DeEntitize(a.GetAttributeValue("href", ""));
            foreach (var site in Sites)
            {
                var m = site.Link.Match(href);
                if (!m.Success) continue;
                var text = Clean(a.InnerText);
                if (text.Length >= 3 && !IsButtonText(text))
                {
                    var key = $"{site.Prefix}:{m.Groups[site.IdGroup].Value}";
                    if (!best.TryGetValue(key, out var cur) || text.Length > cur.Text.Length)
                        best[key] = (site, m.Groups[site.IdGroup].Value, site.Canonical(m), a, text);
                }
                break;   // the link belongs to this site
            }
        }

        var jobs = new List<JobDto>();
        foreach (var (key, (site, _, url, node, title)) in best)
        {
            var (company, location) = ReadCompanyAndLocation(node, title);
            jobs.Add(new JobDto
            {
                Source = site.Source,
                ExternalId = key,
                Title = title.Length > 300 ? title[..300] : title,
                CompanyName = company,
                Location = location,
                JobUrl = url,                      // canonical link, tracking parameters dropped
                PublishedAt = DateTime.UtcNow
            });
        }
        return jobs;
    }

    private static (string? Company, string? Location) ReadCompanyAndLocation(HtmlNode anchor, string title)
    {
        // Walk up to the card: the largest ancestor that still contains only this one job's links.
        var card = anchor;
        for (var i = 0; i < 5 && card.ParentNode is { } p; i++)
        {
            if (DistinctJobLinks(p) > 1) break;
            card = p;
        }

        var lines = Lines(card)
            .Where(l => !l.Equals(title, StringComparison.OrdinalIgnoreCase) && l.Length is >= 2 and <= 120)
            .Where(l => !NoiseFragments.Any(n => l.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Take(3).ToList();
        if (lines.Count == 0) return (null, null);

        // "Company · Location" on one line, or two separate lines.
        var first = lines[0];
        foreach (var sep in new[] { " · ", " • ", " - ", " | " })
        {
            var idx = first.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0) return (first[..idx].Trim(), first[(idx + sep.Length)..].Trim());
        }
        return (first, lines.Count > 1 ? lines[1] : null);
    }

    private static int DistinctJobLinks(HtmlNode node)
    {
        var anchors = node.SelectNodes(".//a[@href]");
        if (anchors is null) return 0;
        var keys = new HashSet<string>();
        foreach (var a in anchors)
        {
            var href = HtmlEntity.DeEntitize(a.GetAttributeValue("href", ""));
            foreach (var site in Sites)
            {
                var m = site.Link.Match(href);
                if (m.Success) { keys.Add($"{site.Prefix}:{m.Groups[site.IdGroup].Value}"); break; }
            }
        }
        return keys.Count;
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
        text.StartsWith("apply ", StringComparison.OrdinalIgnoreCase) || text.StartsWith("save ", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("more", StringComparison.OrdinalIgnoreCase);

    private static string Clean(string s) => Regex.Replace(HtmlEntity.DeEntitize(s).Replace(' ', ' '), @"\s+", " ").Trim();
}
