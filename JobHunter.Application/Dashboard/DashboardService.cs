using JobHunter.Application.Abstractions;
using JobHunter.Application.Applications;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Dashboard;

/// <summary>A top match with what the dashboard shows about it.</summary>
public record MatchCard(
    int MatchId, int JobId, string Title, string? Company, string? Location, string Source, int Score,
    List<string> MatchingSkills, List<string> MissingSkills, string? JobUrl, bool IsSaved);

public record RecentSearch(DateTime StartedAt, string Source, SearchStatus Status, int ResultCount, int NewJobCount, string Search);

public record DashboardStats(
    int TotalDiscovered, int NewJobs, int MatchingJobs, int ApplicationsSent,
    int PendingApproval, int FailedApplications, int Interviews,
    int MatchThreshold, List<MatchCard> TopMatches, List<JobApplication> AwaitingApproval,
    int StrongMatches, int SavedJobs, bool SearchEnabled, List<RecentSearch> RecentSearches);

public class DashboardService(IAppDbContext db)
{
    public static readonly TimeSpan NewJobWindow = TimeSpan.FromHours(24);
    /// <summary>The fixed bar for the "strong matches" card.</summary>
    public const int StrongScore = 80;
    private const int ShownSkills = 4;

    public async Task<DashboardStats> GetAsync(string userId, CancellationToken ct = default)
    {
        var prefs = await db.UserJobPreferences.AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
        // "Matching" means at or above the lowest threshold among the user's active search profiles.
        var thresholds = prefs.Where(p => p.IsActive).Select(p => p.MinimumMatchScore).ToList();
        var threshold = thresholds.Count > 0 ? thresholds.Min() : JobApplicationService.DefaultThreshold;

        var since = DateTime.UtcNow - NewJobWindow;
        var total = await db.Jobs.CountAsync(ct);
        var fresh = await db.Jobs.CountAsync(j => j.DiscoveredAt >= since, ct);

        // Jobs the user dismissed do not count, and do not show up.
        var live = db.JobMatchResults.Where(r => r.UserId == userId &&
            !db.UserJobStates.Any(s => s.UserId == userId && s.JobId == r.JobId && s.IsDismissed));
        var matching = await live.CountAsync(r => r.MatchScore >= threshold, ct);
        var strong = await live.CountAsync(r => r.MatchScore >= StrongScore, ct);
        var saved = await db.UserJobStates.CountAsync(s => s.UserId == userId && s.IsSaved, ct);

        var byStatus = await db.JobApplications.AsNoTracking().Where(a => a.UserId == userId)
            .GroupBy(a => a.Status).Select(g => new { Status = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Status, x => x.N, ct);
        int S(ApplicationStatus s) => byStatus.GetValueOrDefault(s);
        var sent = await db.JobApplications.CountAsync(a => a.UserId == userId && a.AppliedAt != null, ct);

        var topRows = await live.AsNoTracking().Include(r => r.Job)
            .OrderByDescending(r => r.MatchScore).ThenByDescending(r => r.CreatedAt).Take(5).ToListAsync(ct);
        var savedIds = (await db.UserJobStates.AsNoTracking()
            .Where(s => s.UserId == userId && s.IsSaved && topRows.Select(r => r.JobId).Contains(s.JobId))
            .Select(s => s.JobId).ToListAsync(ct)).ToHashSet();
        var top = topRows.Select(r => new MatchCard(
            r.Id, r.JobId, r.Job.Title, r.Job.CompanyName, r.Job.Location, r.Job.Source, r.MatchScore,
            MatchQueryService.ReadList(r.MatchingSkillsJson).Take(ShownSkills).ToList(),
            MatchQueryService.ReadList(r.MissingSkillsJson).Take(ShownSkills).ToList(),
            r.Job.JobUrl, savedIds.Contains(r.JobId))).ToList();

        var awaiting = await db.JobApplications.AsNoTracking().Include(a => a.Job)
            .Where(a => a.UserId == userId && a.Status == ApplicationStatus.PendingApproval)
            .OrderByDescending(a => a.Id).Take(5).ToListAsync(ct);

        var searchEnabled = !await db.Users.AnyAsync(u => u.Id == userId && !u.SearchEnabled, ct);

        return new DashboardStats(total, fresh, matching, sent, S(ApplicationStatus.PendingApproval),
            S(ApplicationStatus.Failed), S(ApplicationStatus.Interview), threshold, top, awaiting,
            strong, saved, searchEnabled, await RecentSearchesAsync(prefs, ct));
    }

    /// <summary>
    /// The latest searches that were run for this user's own profiles. Searches are matched by their criteria text, so
    /// a search shared with other users shows too, but nothing about anyone else's profile does.
    /// </summary>
    private async Task<List<RecentSearch>> RecentSearchesAsync(List<UserJobPreference> prefs, CancellationToken ct)
    {
        var keys = prefs.Select(JobDiscoveryService.KeyFor).Distinct().ToList();
        if (keys.Count == 0) return new();

        var logs = await db.SearchExecutionLogs.AsNoTracking()
            .Where(l => l.Query != null && keys.Contains(l.Query)).OrderByDescending(l => l.StartedAt).Take(8).ToListAsync(ct);
        return logs.Select(l => new RecentSearch(l.StartedAt, l.SourceKey, l.Status, l.ResultCount, l.NewJobCount, TitlesOf(l.Query!))).ToList();
    }

    /// <summary>"titles=A|B; kw=..." becomes "A, B".</summary>
    public static string TitlesOf(string query)
    {
        const string prefix = "titles=";
        var start = query.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) return query.Length > 60 ? query[..60] : query;
        var end = query.IndexOf(';', start);
        var titles = query[(start + prefix.Length)..(end < 0 ? query.Length : end)];
        return titles.Replace("|", ", ");
    }
}
