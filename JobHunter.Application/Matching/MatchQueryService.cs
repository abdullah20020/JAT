using System.Text.Json;
using JobHunter.Application.Abstractions;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Matching;

public record MatchListFilter(
    int? MinScore = null, string? Company = null, string? Location = null,
    EmploymentType? EmploymentType = null, DateTime? Since = null, int Page = 1, int PageSize = 20,
    JobListState State = JobListState.Active);

/// <summary>A match with the user's saved/dismissed state for its job.</summary>
public record MatchListItem(JobMatchResult Result, bool IsSaved, bool IsDismissed);

/// <summary>Read side for the Matching Results pages. Always scoped to the user.</summary>
public class MatchQueryService(IAppDbContext db)
{
    public async Task<PagedResult<MatchListItem>> ListAsync(string userId, MatchListFilter f, CancellationToken ct = default)
    {
        var q = db.JobMatchResults.AsNoTracking().Include(r => r.Job).Where(r => r.UserId == userId);
        if (f.MinScore is { } min) q = q.Where(r => r.MatchScore >= min);
        if (!string.IsNullOrWhiteSpace(f.Company)) q = q.Where(r => r.Job.CompanyName != null && r.Job.CompanyName.Contains(f.Company));
        if (!string.IsNullOrWhiteSpace(f.Location)) q = q.Where(r => r.Job.Location != null && r.Job.Location.Contains(f.Location));
        if (f.EmploymentType is { } et) q = q.Where(r => r.Job.EmploymentType == et);
        if (f.Since is { } since) q = q.Where(r => r.CreatedAt >= since);

        q = f.State switch
        {
            JobListState.Saved => q.Where(r => db.UserJobStates.Any(s => s.UserId == userId && s.JobId == r.JobId && s.IsSaved)),
            JobListState.Dismissed => q.Where(r => db.UserJobStates.Any(s => s.UserId == userId && s.JobId == r.JobId && s.IsDismissed)),
            JobListState.All => q,
            _ => q.Where(r => !db.UserJobStates.Any(s => s.UserId == userId && s.JobId == r.JobId && s.IsDismissed))
        };

        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 5, 100);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(r => r.MatchScore).ThenByDescending(r => r.CreatedAt)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var jobIds = rows.Select(r => r.JobId).ToList();
        var states = await db.UserJobStates.AsNoTracking().Where(s => s.UserId == userId && jobIds.Contains(s.JobId))
            .Select(s => new { s.JobId, s.IsSaved, s.IsDismissed }).ToListAsync(ct);
        var items = rows.Select(r =>
        {
            var s = states.FirstOrDefault(x => x.JobId == r.JobId);
            return new MatchListItem(r, s?.IsSaved ?? false, s?.IsDismissed ?? false);
        }).ToList();
        return new(items, total, page, size);
    }

    public Task<JobMatchResult?> GetAsync(string userId, int id, CancellationToken ct = default) =>
        db.JobMatchResults.AsNoTracking().Include(r => r.Job)
            .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct);

    /// <summary>Saved/dismissed state of one job for one user.</summary>
    public async Task<(bool IsSaved, bool IsDismissed)> StateOfAsync(string userId, int jobId, CancellationToken ct = default)
    {
        var s = await db.UserJobStates.AsNoTracking().Where(x => x.UserId == userId && x.JobId == jobId)
            .Select(x => new { x.IsSaved, x.IsDismissed }).FirstOrDefaultAsync(ct);
        return (s?.IsSaved ?? false, s?.IsDismissed ?? false);
    }

    public static List<string> ReadList(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }
}
