using JobHunter.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Jobs;

public record DiscoverySummary(int Profiles, int Fetched, int Stored, int FailedSources)
{
    /// <summary>True when something failed and nothing at all came back: worth retrying.</summary>
    public bool AllSourcesFailed => FailedSources > 0 && Fetched == 0 && Stored == 0;
}

/// <summary>
/// Searches every registered source for every active search profile and stores new jobs.
/// A failing source never stops the others. Called by the background worker (Phase 4), never by controllers.
/// </summary>
public class JobDiscoveryService(
    IAppDbContext db,
    IEnumerable<IJobSource> sources,
    JobIngestionService ingestion,
    ILogger<JobDiscoveryService> logger)
{
    public async Task<DiscoverySummary> DiscoverAsync(CancellationToken ct = default)
    {
        // Only profiles of users who have not paused automated searches.
        var profiles = await db.UserJobPreferences.AsNoTracking()
            .Where(p => p.IsActive && !db.Users.Any(u => u.Id == p.UserId && !u.SearchEnabled)).ToListAsync(ct);
        // A source switched off in the JobSources table is skipped for everyone.
        var disabled = (await db.JobSources.AsNoTracking().Where(s => !s.IsEnabled).Select(s => s.Key).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int fetched = 0, stored = 0, failed = 0;

        // Many users may share the same search; query each distinct one once per source.
        var criteria = profiles.Select(p => new JobSearchCriteria(
                JobFilter.SplitList(p.JobTitle), JobFilter.SplitList(p.Keywords),
                JobFilter.SplitList(p.ExcludedKeywords), p.PreferredLocation, p.WorkMode))
            .DistinctBy(c => string.Join('|', c.Titles) + "#" + string.Join('|', c.Keywords) + "#" +
                             string.Join('|', c.ExcludedKeywords) + "#" + c.Location + "#" + c.WorkMode)
            .ToList();

        foreach (var source in sources.Where(s => !disabled.Contains(s.Name)))
        {
            foreach (var c in criteria)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var jobs = await source.SearchAsync(c, ct);
                    fetched += jobs.Count;
                    stored += await ingestion.IngestAsync(jobs, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    logger.LogWarning(ex, "Job source {Source} failed", source.Name);
                    break; // skip this source for the remaining profiles; other sources continue
                }
            }
        }

        logger.LogInformation("Discovery finished: {Profiles} profiles, {Fetched} fetched, {Stored} new, {Failed} source failures",
            profiles.Count, fetched, stored, failed);
        return new DiscoverySummary(profiles.Count, fetched, stored, failed);
    }
}
