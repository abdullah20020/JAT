using JobHunter.Application.Abstractions;
using JobHunter.Application.Applications;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Dashboard;

public record DashboardStats(
    int TotalDiscovered, int NewJobs, int MatchingJobs, int ApplicationsSent,
    int PendingApproval, int FailedApplications, int Interviews,
    int MatchThreshold, List<JobMatchResult> TopMatches, List<JobApplication> AwaitingApproval);

public class DashboardService(IAppDbContext db)
{
    public static readonly TimeSpan NewJobWindow = TimeSpan.FromHours(24);

    public async Task<DashboardStats> GetAsync(string userId, CancellationToken ct = default)
    {
        // "Matching" means at or above the lowest threshold among the user's active search profiles.
        var thresholds = await db.UserJobPreferences.AsNoTracking()
            .Where(p => p.UserId == userId && p.IsActive).Select(p => p.MinimumMatchScore).ToListAsync(ct);
        var threshold = thresholds.Count > 0 ? thresholds.Min() : JobApplicationService.DefaultThreshold;

        var since = DateTime.UtcNow - NewJobWindow;
        var total = await db.Jobs.CountAsync(ct);
        var fresh = await db.Jobs.CountAsync(j => j.DiscoveredAt >= since, ct);
        var matching = await db.JobMatchResults.CountAsync(r => r.UserId == userId && r.MatchScore >= threshold, ct);

        var byStatus = await db.JobApplications.AsNoTracking().Where(a => a.UserId == userId)
            .GroupBy(a => a.Status).Select(g => new { Status = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Status, x => x.N, ct);
        int S(ApplicationStatus s) => byStatus.GetValueOrDefault(s);
        var sent = await db.JobApplications.CountAsync(a => a.UserId == userId && a.AppliedAt != null, ct);

        var top = await db.JobMatchResults.AsNoTracking().Include(r => r.Job)
            .Where(r => r.UserId == userId).OrderByDescending(r => r.MatchScore).ThenByDescending(r => r.CreatedAt)
            .Take(5).ToListAsync(ct);
        var awaiting = await db.JobApplications.AsNoTracking().Include(a => a.Job)
            .Where(a => a.UserId == userId && a.Status == ApplicationStatus.PendingApproval)
            .OrderByDescending(a => a.Id).Take(5).ToListAsync(ct);

        return new DashboardStats(total, fresh, matching, sent, S(ApplicationStatus.PendingApproval),
            S(ApplicationStatus.Failed), S(ApplicationStatus.Interview), threshold, top, awaiting);
    }
}
