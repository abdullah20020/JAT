using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Jobs;

/// <summary>Normalizes jobs, drops duplicates and stores the new ones. Safe to run repeatedly (idempotent).</summary>
public class JobIngestionService(IAppDbContext db, ILogger<JobIngestionService> logger)
{
    /// <returns>The number of newly stored jobs.</returns>
    public async Task<int> IngestAsync(IEnumerable<JobDto> incoming, CancellationToken ct = default)
    {
        var candidates = new List<(JobDto Dto, string Hash)>();
        var seen = new HashSet<string>();
        foreach (var raw in incoming)
        {
            if (string.IsNullOrWhiteSpace(raw.Title) || string.IsNullOrWhiteSpace(raw.Source)) continue;
            var dto = JobNormalizer.Normalize(raw);
            var hash = JobNormalizer.ContentHash(dto);
            if (seen.Add(Key(dto, hash))) candidates.Add((dto, hash));
        }
        if (candidates.Count == 0) return 0;

        await TouchSeenAsync(candidates, ct);   // jobs we already know were seen again
        var fresh = await FilterExistingAsync(candidates, ct);
        if (fresh.Count == 0) return 0;

        foreach (var (dto, hash) in fresh) db.Jobs.Add(ToEntity(dto, hash));
        try
        {
            await db.SaveChangesAsync(ct);
            return fresh.Count;
        }
        catch (DbUpdateException ex)
        {
            // A concurrent worker stored some of them first (unique index). Re-check and keep going.
            logger.LogInformation("Duplicate race during ingestion ({ErrorType}); retrying one by one", ex.GetType().Name);
            foreach (var e in db.Jobs.Local.Where(j => j.Id == 0).ToList()) db.Jobs.Entry(e).State = EntityState.Detached;
            return await IngestOneByOneAsync(fresh, ct);
        }
    }

    /// <summary>
    /// Refreshes LastSeenAt on jobs a source still lists. Done at most once an hour per job, so a 5-minute cycle
    /// does not rewrite every row every time.
    /// </summary>
    private async Task TouchSeenAsync(List<(JobDto Dto, string Hash)> items, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var stale = now.AddHours(-1);
        var touched = 0;

        foreach (var g in items.Where(i => i.Dto.ExternalId != null).GroupBy(i => i.Dto.Source))
        {
            var ext = g.Select(i => i.Dto.ExternalId!).ToList();
            var jobs = await db.Jobs.Where(j => j.Source == g.Key && j.ExternalId != null && ext.Contains(j.ExternalId) &&
                                                (j.LastSeenAt == null || j.LastSeenAt < stale)).ToListAsync(ct);
            foreach (var j in jobs) { j.LastSeenAt = now; touched++; }
        }
        var hashes = items.Where(i => i.Dto.ExternalId == null).Select(i => i.Hash).ToList();
        if (hashes.Count > 0)
        {
            var jobs = await db.Jobs.Where(j => j.ExternalId == null && hashes.Contains(j.ContentHash) &&
                                                (j.LastSeenAt == null || j.LastSeenAt < stale)).ToListAsync(ct);
            foreach (var j in jobs) { j.LastSeenAt = now; touched++; }
        }
        if (touched > 0) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Links jobs to users so they are scored for them even when the title does not fit a search profile
    /// (their own search found them, their alert email contained them, or they added them).
    /// </summary>
    public async Task AddLeadsAsync(IEnumerable<string> userIds, IReadOnlyCollection<int> jobIds, string origin, CancellationToken ct = default)
    {
        var users = userIds.Distinct().ToList();
        if (users.Count == 0 || jobIds.Count == 0) return;

        var existing = (await db.UserJobLeads.AsNoTracking().Where(l => users.Contains(l.UserId) && jobIds.Contains(l.JobId))
            .Select(l => new { l.UserId, l.JobId }).ToListAsync(ct)).Select(x => (x.UserId, x.JobId)).ToHashSet();
        foreach (var u in users)
            foreach (var id in jobIds.Distinct())
                if (!existing.Contains((u, id)))
                    db.UserJobLeads.Add(new UserJobLead { UserId = u, JobId = id, Origin = origin });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // A concurrent worker linked the same job first (unique index). Nothing is lost.
            foreach (var e in db.UserJobLeads.Local.Where(l => l.Id == 0).ToList()) db.UserJobLeads.Entry(e).State = EntityState.Detached;
        }
    }

    /// <summary>Looks up the stored job ids for jobs that were just ingested (new or already known).</summary>
    public async Task<List<int>> FindIdsAsync(IEnumerable<JobDto> incoming, CancellationToken ct = default)
    {
        var items = incoming.Where(j => !string.IsNullOrWhiteSpace(j.Title) && !string.IsNullOrWhiteSpace(j.Source))
            .Select(j => JobNormalizer.Normalize(j)).Select(d => (Dto: d, Hash: JobNormalizer.ContentHash(d))).ToList();
        var ids = new List<int>();

        foreach (var g in items.Where(i => i.Dto.ExternalId != null).GroupBy(i => i.Dto.Source))
        {
            var ext = g.Select(i => i.Dto.ExternalId!).Distinct().ToList();
            ids.AddRange(await db.Jobs.AsNoTracking()
                .Where(j => j.Source == g.Key && j.ExternalId != null && ext.Contains(j.ExternalId))
                .Select(j => j.Id).ToListAsync(ct));
        }
        var hashes = items.Where(i => i.Dto.ExternalId == null).Select(i => i.Hash).Distinct().ToList();
        if (hashes.Count > 0)
            ids.AddRange(await db.Jobs.AsNoTracking().Where(j => j.ExternalId == null && hashes.Contains(j.ContentHash))
                .Select(j => j.Id).ToListAsync(ct));
        return ids.Distinct().ToList();
    }

    private async Task<int> IngestOneByOneAsync(List<(JobDto Dto, string Hash)> fresh, CancellationToken ct)
    {
        var stored = 0;
        foreach (var (dto, hash) in fresh)
        {
            if ((await FilterExistingAsync(new() { (dto, hash) }, ct)).Count == 0) continue;
            var entity = ToEntity(dto, hash);
            db.Jobs.Add(entity);
            try { await db.SaveChangesAsync(ct); stored++; }
            catch (DbUpdateException) { db.Jobs.Entry(entity).State = EntityState.Detached; }
        }
        return stored;
    }

    private async Task<List<(JobDto Dto, string Hash)>> FilterExistingAsync(List<(JobDto Dto, string Hash)> items, CancellationToken ct)
    {
        var withId = items.Where(i => i.Dto.ExternalId != null).ToList();
        var withoutId = items.Where(i => i.Dto.ExternalId == null).ToList();
        var existing = new HashSet<string>();

        foreach (var group in withId.GroupBy(i => i.Dto.Source))
        {
            var ids = group.Select(i => i.Dto.ExternalId!).ToList();
            var found = await db.Jobs.AsNoTracking()
                .Where(j => j.Source == group.Key && j.ExternalId != null && ids.Contains(j.ExternalId))
                .Select(j => j.ExternalId!).ToListAsync(ct);
            foreach (var id in found) existing.Add($"{group.Key}|id|{id}");
        }

        if (withoutId.Count > 0)
        {
            var hashes = withoutId.Select(i => i.Hash).ToList();
            var found = await db.Jobs.AsNoTracking()
                .Where(j => j.ExternalId == null && hashes.Contains(j.ContentHash))
                .Select(j => j.ContentHash).ToListAsync(ct);
            foreach (var h in found) existing.Add($"hash|{h}");
        }

        return items.Where(i => !existing.Contains(Key(i.Dto, i.Hash))).ToList();
    }

    private static string Key(JobDto d, string hash) => d.ExternalId != null ? $"{d.Source}|id|{d.ExternalId}" : $"hash|{hash}";

    private static Job ToEntity(JobDto d, string hash) => new()
    {
        ExternalId = d.ExternalId,
        Source = d.Source,
        Title = d.Title,
        CompanyName = d.CompanyName,
        Description = d.Description,
        Location = d.Location,
        EmploymentType = d.EmploymentType,
        WorkMode = d.WorkMode,
        JobUrl = d.JobUrl,
        PublishedAt = d.PublishedAt,
        DiscoveredAt = DateTime.UtcNow,
        LastSeenAt = DateTime.UtcNow,
        ContentHash = hash
    };
}
