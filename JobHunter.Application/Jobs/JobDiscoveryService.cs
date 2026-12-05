using System.Diagnostics;
using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Jobs;

public record DiscoverySummary(int Profiles, int Fetched, int Stored, int FailedSources, int Skipped = 0)
{
    /// <summary>True when something failed and nothing at all came back: worth retrying.</summary>
    public bool AllSourcesFailed => FailedSources > 0 && Fetched == 0 && Stored == 0;
}

/// <summary>How often the same search may run again, per source. A search that failed is retried sooner.</summary>
public class DiscoverySettings
{
    public int DefaultIntervalMinutes { get; set; } = 60;
    public int FailedRetryMinutes { get; set; } = 10;
    public int LogRetentionDays { get; set; } = 30;
    /// <summary>Per-source overrides in minutes (0 = search every cycle). Greenhouse is cached and cheap, so it runs often.</summary>
    public Dictionary<string, int> SourceIntervals { get; set; } = new(StringComparer.OrdinalIgnoreCase) { ["Greenhouse"] = 5 };

    public DiscoverySettings Validated() => new()
    {
        DefaultIntervalMinutes = Math.Clamp(DefaultIntervalMinutes, 0, 1440),
        FailedRetryMinutes = Math.Clamp(FailedRetryMinutes, 0, 1440),
        LogRetentionDays = Math.Clamp(LogRetentionDays, 1, 365),
        SourceIntervals = new Dictionary<string, int>(
            (SourceIntervals ?? new()).ToDictionary(kv => kv.Key, kv => Math.Clamp(kv.Value, 0, 1440)), StringComparer.OrdinalIgnoreCase)
    };

    public TimeSpan IntervalFor(string source) =>
        TimeSpan.FromMinutes(SourceIntervals.TryGetValue(source, out var m) ? m : DefaultIntervalMinutes);
}

/// <summary>
/// Searches every registered source for every active search profile and stores new jobs.
/// - The same search (source + profile criteria) is not repeated before its interval has passed, so a 5-minute cycle does not
///   spend provider quota every time.
/// - Every search is written to SearchExecutionLog and the source's status row is updated.
/// - A failing source never stops the others. Jobs found for a profile are linked to the users with that profile, so they are scored for them.
/// Called by the background worker, never by controllers.
/// </summary>
public class JobDiscoveryService(
    IAppDbContext db,
    IEnumerable<IJobSource> sources,
    JobIngestionService ingestion,
    ILogger<JobDiscoveryService> logger,
    DiscoverySettings? settings = null)
{
    private readonly DiscoverySettings _s = (settings ?? new DiscoverySettings()).Validated();

    private record Group(JobSearchCriteria Criteria, string Key, List<string> UserIds);

    public async Task<DiscoverySummary> DiscoverAsync(CancellationToken ct = default)
    {
        // Only profiles of users who have not paused automated searches.
        var profiles = await db.UserJobPreferences.AsNoTracking()
            .Where(p => p.IsActive && !db.Users.Any(u => u.Id == p.UserId && !u.SearchEnabled)).ToListAsync(ct);
        // A source switched off in the JobSources table is skipped for everyone.
        var disabled = (await db.JobSources.AsNoTracking().Where(s => !s.IsEnabled).Select(s => s.Key).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Many users may share the same search: run each distinct one once per source.
        var groups = profiles
            .Select(p => (Pref: p, Criteria: CriteriaFor(p)))
            .GroupBy(x => CriteriaKey(x.Criteria))
            .Select(g => new Group(g.First().Criteria, g.Key, g.Select(x => x.Pref.UserId).Distinct().ToList()))
            .ToList();

        var recent = await LatestSearchesAsync(ct);
        int fetched = 0, stored = 0, failed = 0, skipped = 0;

        foreach (var source in sources.Where(s => !disabled.Contains(s.Name)))
        {
            var interval = _s.IntervalFor(source.Name);
            int attempted = 0, succeeded = 0;
            string? lastError = null;

            foreach (var g in groups)
            {
                ct.ThrowIfCancellationRequested();
                if (recent.TryGetValue((source.Name, g.Key), out var last))
                {
                    var wait = last.Status == SearchStatus.Failed ? TimeSpan.FromMinutes(_s.FailedRetryMinutes) : interval;
                    if (DateTime.UtcNow - last.StartedAt < wait) { skipped++; continue; }
                }

                attempted++;
                var log = new SearchExecutionLog { SourceKey = source.Name, Query = g.Key, StartedAt = DateTime.UtcNow, UserId = g.UserIds.Count == 1 ? g.UserIds[0] : null };
                var sw = Stopwatch.StartNew();
                try
                {
                    var jobs = await source.SearchAsync(g.Criteria, ct);
                    var added = await ingestion.IngestAsync(jobs, ct);
                    // Jobs found by a user's own search are scored for that user, whatever their exact title.
                    await ingestion.AddLeadsAsync(g.UserIds, await ingestion.FindIdsAsync(jobs, ct), "Search", ct);

                    fetched += jobs.Count; stored += added; succeeded++;
                    log.ResultCount = jobs.Count; log.NewJobCount = added; log.Status = SearchStatus.Success;
                    sw.Stop(); log.DurationMs = (int)sw.ElapsedMilliseconds;
                    db.SearchExecutionLogs.Add(log);
                    await db.SaveChangesAsync(ct);
                    recent[(source.Name, g.Key)] = log;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    lastError = ex.GetType().Name;
                    logger.LogWarning(ex, "Job source {Source} failed", source.Name);
                    sw.Stop();
                    log.Status = SearchStatus.Failed; log.DurationMs = (int)sw.ElapsedMilliseconds;
                    log.Error = $"{ex.GetType().Name}: {Clip(Redact(ex.Message), 300)}";
                    await TryLogAsync(log, ct);
                    recent[(source.Name, g.Key)] = log;
                    break;   // skip this source for the remaining profiles this cycle; other sources continue
                }
            }

            if (attempted > 0) await UpdateSourceStatusAsync(source.Name, succeeded > 0 && lastError is null, lastError, ct);
        }

        await PurgeOldLogsAsync(ct);
        logger.LogInformation("Discovery finished: {Profiles} profiles, {Fetched} fetched, {Stored} new, {Failed} source failures, {Skipped} searches skipped (not due yet)",
            profiles.Count, fetched, stored, failed, skipped);
        return new DiscoverySummary(profiles.Count, fetched, stored, failed, skipped);
    }

    /// <summary>The most recent run of every (source, search) in the last day. Used to decide what is due.</summary>
    private async Task<Dictionary<(string Source, string Key), SearchExecutionLog>> LatestSearchesAsync(CancellationToken ct)
    {
        var since = DateTime.UtcNow.AddDays(-1);
        var logs = await db.SearchExecutionLogs.AsNoTracking()
            .Where(l => l.StartedAt >= since && l.Query != null).OrderByDescending(l => l.StartedAt).ToListAsync(ct);
        var map = new Dictionary<(string, string), SearchExecutionLog>();
        foreach (var l in logs) map.TryAdd((l.SourceKey, l.Query!), l);
        return map;
    }

    private async Task UpdateSourceStatusAsync(string key, bool ok, string? error, CancellationToken ct)
    {
        var row = await db.JobSources.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) return;
        row.LastRunAt = DateTime.UtcNow;
        if (ok) { row.LastSuccessAt = DateTime.UtcNow; row.LastError = null; row.ConsecutiveFailures = 0; }
        else { row.ConsecutiveFailures++; row.LastError = error; }
        await db.SaveChangesAsync(ct);
    }

    private async Task TryLogAsync(SearchExecutionLog log, CancellationToken ct)
    {
        try { db.SearchExecutionLogs.Add(log); await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.SearchExecutionLogs.Entry(log).State = EntityState.Detached; }
    }

    private async Task PurgeOldLogsAsync(CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-_s.LogRetentionDays);
        var old = await db.SearchExecutionLogs.Where(l => l.StartedAt < cutoff).Take(1000).ToListAsync(ct);
        if (old.Count == 0) return;
        db.SearchExecutionLogs.RemoveRange(old);
        await db.SaveChangesAsync(ct);
    }

    public static JobSearchCriteria CriteriaFor(UserJobPreference p) => new(
        JobFilter.SplitList(p.JobTitle), JobFilter.SplitList(p.Keywords),
        JobFilter.SplitList(p.ExcludedKeywords), p.PreferredLocation, p.WorkMode);

    /// <summary>The log text of the search a profile produces. The dashboard uses it to find a user's own searches.</summary>
    public static string KeyFor(UserJobPreference p) => CriteriaKey(CriteriaFor(p));

    /// <summary>A stable text for one search (job titles, keywords, exclusions, place, work mode). It holds no personal data.</summary>
    public static string CriteriaKey(JobSearchCriteria c) =>
        Clip($"titles={string.Join('|', c.Titles)}; kw={string.Join('|', c.Keywords)}; excl={string.Join('|', c.ExcludedKeywords)}; loc={c.Location}; mode={c.WorkMode}", 500);

    /// <summary>Error text is stored for the operator: links and key-like values are removed first, since some providers carry keys in URLs.</summary>
    public static string Redact(string message)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(message ?? "", @"https?://\S+", "[url]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"bearer\s+\S+", "Bearer [hidden]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(s, @"(key|token|secret|password|authorization)\s*[=:]\s*\S+", "$1=[hidden]",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static string Clip(string s, int max) => s.Length > max ? s[..max] : s;
}
