using System.Text.Json;
using JobHunter.Application.Abstractions;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Matching;

public record MatchListFilter(
    int? MinScore = null, string? Company = null, string? Location = null,
    EmploymentType? EmploymentType = null, DateTime? Since = null, int Page = 1, int PageSize = 20);

/// <summary>Read side for the Matching Results pages. Always scoped to the user.</summary>
public class MatchQueryService(IAppDbContext db)
{
    public async Task<PagedResult<JobMatchResult>> ListAsync(string userId, MatchListFilter f, CancellationToken ct = default)
    {
        var q = db.JobMatchResults.AsNoTracking().Include(r => r.Job).Where(r => r.UserId == userId);
        if (f.MinScore is { } min) q = q.Where(r => r.MatchScore >= min);
        if (!string.IsNullOrWhiteSpace(f.Company)) q = q.Where(r => r.Job.CompanyName != null && r.Job.CompanyName.Contains(f.Company));
        if (!string.IsNullOrWhiteSpace(f.Location)) q = q.Where(r => r.Job.Location != null && r.Job.Location.Contains(f.Location));
        if (f.EmploymentType is { } et) q = q.Where(r => r.Job.EmploymentType == et);
        if (f.Since is { } since) q = q.Where(r => r.CreatedAt >= since);

        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 5, 100);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(r => r.MatchScore).ThenByDescending(r => r.CreatedAt)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new(items, total, page, size);
    }

    public Task<JobMatchResult?> GetAsync(string userId, int id, CancellationToken ct = default) =>
        db.JobMatchResults.AsNoTracking().Include(r => r.Job)
            .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct);

    public static List<string> ReadList(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }
}
