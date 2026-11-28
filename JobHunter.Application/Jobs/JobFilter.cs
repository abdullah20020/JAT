using JobHunter.Domain.Enums;

namespace JobHunter.Application.Jobs;

/// <summary>Local relevance filter for sources that cannot search server-side.</summary>
public static class JobFilter
{
    public static bool Matches(JobDto job, JobSearchCriteria c)
    {
        var title = job.Title.ToLowerInvariant();
        var text = (title + " " + (job.Description ?? "")).ToLowerInvariant();

        if (c.ExcludedKeywords.Any(k => text.Contains(k.ToLowerInvariant()))) return false;

        if (c.WorkMode != WorkMode.Any && job.WorkMode != WorkMode.Any && job.WorkMode != c.WorkMode) return false;

        if (!string.IsNullOrWhiteSpace(c.Location) && job.WorkMode != WorkMode.Remote)
        {
            var loc = (job.Location ?? "").ToLowerInvariant();
            var wanted = c.Location.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (loc.Length > 0 && !wanted.Any(w => loc.Contains(w.ToLowerInvariant()))) return false;
        }

        // Title: every significant word of at least one wanted title must appear in the job title.
        var titleOk = c.Titles.Count == 0 || c.Titles.Any(t =>
        {
            var words = Words(t);
            return words.Count > 0 && words.All(title.Contains);
        });
        if (!titleOk) return false;

        return c.Keywords.Count == 0 || c.Keywords.Any(k => text.Contains(k.ToLowerInvariant()));
    }

    private static List<string> Words(string s) =>
        s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Where(w => w.Length > 1).ToList();

    public static List<string> SplitList(string? s) =>
        (s ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
