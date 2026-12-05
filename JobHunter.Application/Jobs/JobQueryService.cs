using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Jobs;

public record JobListFilter(
    string? Company = null, string? Location = null, EmploymentType? EmploymentType = null,
    DateTime? Since = null, string? Search = null, int Page = 1, int PageSize = 20);

/// <summary>Which of a user's jobs to show: everything not dismissed (default), only saved, only dismissed, or all.</summary>
public enum JobListState { Active = 0, Saved = 1, Dismissed = 2, All = 3 }

/// <summary>A job plus what this user has on it (match score, application status, saved/dismissed), if anything.</summary>
public record UserJobItem(
    Job Job, int? MatchScore, int? MatchId, ApplicationStatus? ApplicationStatus, int? ApplicationId,
    bool IsSaved = false, bool IsDismissed = false);

public record UserJobFilter(
    int? MinScore = null, ApplicationStatus? ApplicationStatus = null, string? Company = null, string? Location = null,
    EmploymentType? EmploymentType = null, DateTime? Since = null, string? Search = null, int Page = 1, int PageSize = 20,
    JobListState State = JobListState.Active);

public record PagedResult<T>(List<T> Items, int Total, int Page, int PageSize)
{
    public int Pages => (int)Math.Ceiling(Total / (double)PageSize);
}

public class JobQueryService(IAppDbContext db)
{
    public async Task<PagedResult<Job>> ListAsync(JobListFilter f, CancellationToken ct = default)
    {
        var q = db.Jobs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(f.Company)) q = q.Where(j => j.CompanyName != null && j.CompanyName.Contains(f.Company));
        if (!string.IsNullOrWhiteSpace(f.Location)) q = q.Where(j => j.Location != null && j.Location.Contains(f.Location));
        if (!string.IsNullOrWhiteSpace(f.Search)) q = q.Where(j => j.Title.Contains(f.Search));
        if (f.EmploymentType is { } et) q = q.Where(j => j.EmploymentType == et);
        if (f.Since is { } since) q = q.Where(j => j.DiscoveredAt >= since);

        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 5, 100);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(j => j.DiscoveredAt).ThenByDescending(j => j.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new(items, total, page, size);
    }

    /// <summary>Job list for one user, filterable by that user's match score, application status and saved/dismissed state.</summary>
    public async Task<PagedResult<UserJobItem>> ListForUserAsync(string userId, UserJobFilter f, CancellationToken ct = default)
    {
        var q = db.Jobs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(f.Company)) q = q.Where(j => j.CompanyName != null && j.CompanyName.Contains(f.Company));
        if (!string.IsNullOrWhiteSpace(f.Location)) q = q.Where(j => j.Location != null && j.Location.Contains(f.Location));
        if (!string.IsNullOrWhiteSpace(f.Search)) q = q.Where(j => j.Title.Contains(f.Search));
        if (f.EmploymentType is { } et) q = q.Where(j => j.EmploymentType == et);
        if (f.Since is { } since) q = q.Where(j => j.DiscoveredAt >= since);
        if (f.MinScore is { } min)
            q = q.Where(j => db.JobMatchResults.Any(r => r.UserId == userId && r.JobId == j.Id && r.MatchScore >= min));
        if (f.ApplicationStatus is { } st)
            q = q.Where(j => db.JobApplications.Any(a => a.UserId == userId && a.JobId == j.Id && a.Status == st));

        q = f.State switch
        {
            JobListState.Saved => q.Where(j => db.UserJobStates.Any(s => s.UserId == userId && s.JobId == j.Id && s.IsSaved)),
            JobListState.Dismissed => q.Where(j => db.UserJobStates.Any(s => s.UserId == userId && s.JobId == j.Id && s.IsDismissed)),
            JobListState.All => q,
            _ => q.Where(j => !db.UserJobStates.Any(s => s.UserId == userId && s.JobId == j.Id && s.IsDismissed))
        };

        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 5, 100);
        var total = await q.CountAsync(ct);
        var jobs = await q.OrderByDescending(j => j.DiscoveredAt).ThenByDescending(j => j.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var ids = jobs.Select(j => j.Id).ToList();
        var scores = await db.JobMatchResults.AsNoTracking().Where(r => r.UserId == userId && ids.Contains(r.JobId))
            .Select(r => new { r.JobId, r.Id, r.MatchScore }).ToListAsync(ct);
        var apps = await db.JobApplications.AsNoTracking().Where(a => a.UserId == userId && ids.Contains(a.JobId))
            .Select(a => new { a.JobId, a.Id, a.Status }).ToListAsync(ct);
        var states = await db.UserJobStates.AsNoTracking().Where(s => s.UserId == userId && ids.Contains(s.JobId))
            .Select(s => new { s.JobId, s.IsSaved, s.IsDismissed }).ToListAsync(ct);

        var items = jobs.Select(j =>
        {
            var m = scores.Where(x => x.JobId == j.Id).OrderByDescending(x => x.MatchScore).FirstOrDefault();
            var a = apps.FirstOrDefault(x => x.JobId == j.Id);
            var s = states.FirstOrDefault(x => x.JobId == j.Id);
            return new UserJobItem(j, m?.MatchScore, m?.Id, a?.Status, a?.Id, s?.IsSaved ?? false, s?.IsDismissed ?? false);
        }).ToList();
        return new(items, total, page, size);
    }

    /// <summary>One job with the current user's match, application and saved/dismissed state (if any).</summary>
    public async Task<UserJobItem?> GetForUserAsync(string userId, int id, CancellationToken ct = default)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return null;
        var m = await db.JobMatchResults.AsNoTracking().Where(r => r.UserId == userId && r.JobId == id)
            .OrderByDescending(r => r.MatchScore).Select(r => new { r.Id, r.MatchScore }).FirstOrDefaultAsync(ct);
        var a = await db.JobApplications.AsNoTracking().Where(x => x.UserId == userId && x.JobId == id)
            .Select(x => new { x.Id, x.Status }).FirstOrDefaultAsync(ct);
        var s = await db.UserJobStates.AsNoTracking().Where(x => x.UserId == userId && x.JobId == id)
            .Select(x => new { x.IsSaved, x.IsDismissed }).FirstOrDefaultAsync(ct);
        return new UserJobItem(job, m?.MatchScore, m?.Id, a?.Status, a?.Id, s?.IsSaved ?? false, s?.IsDismissed ?? false);
    }

    public Task<Job?> GetAsync(int id, CancellationToken ct = default) =>
        db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);
}
