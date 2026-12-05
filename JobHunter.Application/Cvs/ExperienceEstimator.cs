using System.Text.RegularExpressions;

namespace JobHunter.Application.Cvs;

/// <summary>Works out years of experience from the job date ranges written in the CV, to check the AI's own estimate.</summary>
public static partial class ExperienceEstimator
{
    private const string Months = "jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec";

    [GeneratedRegex(
        @"(?:(?<m1>" + Months + @")[a-z]*\.?,?\s+|(?<n1>0?[1-9]|1[0-2])/)?(?<y1>(?:19|20)\d{2})\s*(?:-|–|—|to|until)\s*" +
        @"(?:(?:(?<m2>" + Months + @")[a-z]*\.?,?\s+|(?<n2>0?[1-9]|1[0-2])/)?(?<y2>(?:19|20)\d{2})|(?<now>present|current|now|ongoing|today|till date|to date))",
        RegexOptions.IgnoreCase)]
    private static partial Regex Range();

    [GeneratedRegex(@"(\d{1,2})\s*\+?\s*(?:years?|yrs?)\s+(?:of\s+)?(?:[\w/&.-]+\s+){0,3}?experience", RegexOptions.IgnoreCase)]
    private static partial Regex Stated();

    /// <summary>Years covered by the given periods, counting overlapping jobs once. Zero when no period can be read.</summary>
    public static decimal FromPeriods(IEnumerable<string?> periods, DateTime now)
    {
        var nowIndex = now.Year * 12 + now.Month;
        var spans = new List<(int Start, int End)>();

        foreach (var period in periods)
        {
            if (string.IsNullOrWhiteSpace(period)) continue;
            foreach (Match m in Range().Matches(period))
            {
                var start = MonthIndex(m.Groups["y1"].Value, m.Groups["m1"].Value, m.Groups["n1"].Value, defaultMonth: 1);
                var end = m.Groups["now"].Success
                    ? nowIndex
                    : MonthIndex(m.Groups["y2"].Value, m.Groups["m2"].Value, m.Groups["n2"].Value, defaultMonth: 12);
                end = Math.Min(end, nowIndex);
                if (end >= start) spans.Add((start, end));
            }
        }
        if (spans.Count == 0) return 0;

        // Merge overlaps so two jobs held at once are not counted twice.
        spans.Sort();
        int months = 0, curStart = spans[0].Start, curEnd = spans[0].End;
        foreach (var (s, e) in spans.Skip(1))
        {
            if (s <= curEnd + 1) curEnd = Math.Max(curEnd, e);
            else { months += curEnd - curStart + 1; (curStart, curEnd) = (s, e); }
        }
        months += curEnd - curStart + 1;
        return Math.Round(months / 12m, 1);
    }

    /// <summary>"7+ years of experience" style statements in the CV text, or null.</summary>
    public static decimal? StatedYears(string text)
    {
        var m = Stated().Match(text);
        return m.Success && int.TryParse(m.Groups[1].Value, out var y) && y is > 0 and <= 45 ? y : null;
    }

    /// <summary>Decides which number to trust. The AI's value is kept unless the CV's own dates or statement clearly disagree.</summary>
    public static (decimal Years, string Source) Reconcile(decimal aiYears, IEnumerable<string?> periods, string cvText, DateTime now)
    {
        var fromDates = FromPeriods(periods, now);
        if (fromDates > 0)
            return Math.Abs(aiYears - fromDates) > 1.5m ? (fromDates, "dates") : (aiYears > 0 ? aiYears : fromDates, aiYears > 0 ? "ai" : "dates");

        var stated = StatedYears(cvText);
        if (stated is { } s && Math.Abs(aiYears - s) > 2m) return (s, "stated");
        return (aiYears, "ai");
    }

    private static int MonthIndex(string year, string monthName, string monthNumber, int defaultMonth)
    {
        var month = defaultMonth;
        if (monthName.Length >= 3) month = Array.IndexOf(Months.Split('|'), monthName[..3].ToLowerInvariant()) + 1;
        else if (int.TryParse(monthNumber, out var n)) month = n;
        return int.Parse(year) * 12 + month;
    }
}
