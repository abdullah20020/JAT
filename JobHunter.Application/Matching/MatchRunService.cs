using System.Text.Json;
using JobHunter.Application.Abstractions;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Matching;

public record MatchRunSummary(int Users, int Evaluated, int Stored, int Rescored = 0);

/// <summary>
/// For every user with an analyzed active CV and active search profiles, scores recently discovered jobs that
/// are relevant to a profile and have not been scored yet. Results are stored and not recalculated, except that
/// results made with an older scoring method are re-scored in place (a few per run) so scores stay comparable.
/// </summary>
public class MatchRunService(
    IAppDbContext db, IJobMatchingService matcher, ILogger<MatchRunService> logger, MatchingSettings? settings = null)
{
    public const int LookbackDays = 14;
    public const int MaxJobsPerUserPerRun = 30;
    public const int MaxRescoresPerUserPerRun = 15;
    public const int CurrentScoringVersion = 2;

    private readonly MatchingSettings _s = (settings ?? new MatchingSettings()).Validated();
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public async Task<MatchRunSummary> RunAsync(CancellationToken ct = default)
    {
        var cvs = await db.UserCVs.AsNoTracking().Include(c => c.Profile)
            .Where(c => c.IsActive && c.Profile != null && !db.Users.Any(u => u.Id == c.UserId && !u.SearchEnabled)).ToListAsync(ct);

        int users = 0, evaluated = 0, stored = 0, rescored = 0;
        var cutoff = DateTime.UtcNow.AddDays(-LookbackDays);

        foreach (var cv in cvs)
        {
            ct.ThrowIfCancellationRequested();
            var data = CvService.ReadData(cv.Profile);
            if (data is null) continue;

            var prefs = await db.UserJobPreferences.AsNoTracking()
                .Where(p => p.UserId == cv.UserId && p.IsActive).ToListAsync(ct);
            if (prefs.Count == 0) continue;
            users++;

            var profileId = cv.Profile!.Id;
            var done = db.JobMatchResults.Where(r => r.UserId == cv.UserId && r.CVProfileId == profileId).Select(r => r.JobId);
            // Jobs that came to this user (their alert emails, jobs they added) are always scored for them.
            var leadIds = await db.UserJobLeads.AsNoTracking().Where(l => l.UserId == cv.UserId)
                .Select(l => l.JobId).ToListAsync(ct);
            var leadSet = leadIds.ToHashSet();
            var jobs = await db.Jobs.AsNoTracking()
                .Where(j => (j.DiscoveredAt >= cutoff || leadIds.Contains(j.Id)) && !done.Contains(j.Id))
                .OrderByDescending(j => j.DiscoveredAt).Take(300).ToListAsync(ct);
            jobs = jobs.OrderByDescending(j => leadSet.Contains(j.Id)).ToList();

            var criteria = prefs.ToDictionary(p => p.Id, p => new JobSearchCriteria(
                JobFilter.SplitList(p.JobTitle), JobFilter.SplitList(p.Keywords), JobFilter.SplitList(p.ExcludedKeywords),
                p.PreferredLocation, p.WorkMode));

            var count = 0;
            var created = new List<(JobMatchResult Row, int Threshold, Job Job)>();
            foreach (var job in jobs)
            {
                if (count >= MaxJobsPerUserPerRun) break;
                var dto = ToDto(job);

                // Relevance gate: the job must fit at least one profile's title/keyword/location filter.
                var relevant = prefs.Where(p => JobFilter.Matches(dto, criteria[p.Id])).ToList();
                if (relevant.Count == 0 && leadSet.Contains(job.Id)) relevant = prefs;   // lead: skip the title gate
                if (relevant.Count == 0) continue;

                var pref = BestProfile(relevant, data, dto);
                var outcome = await matcher.MatchAsync(data, dto, pref, ct);
                evaluated++; count++;

                var row = new JobMatchResult { UserId = cv.UserId, JobId = job.Id, CVProfileId = profileId };
                Apply(row, outcome, pref.Id);
                db.JobMatchResults.Add(row);
                created.Add((row, pref.MinimumMatchScore, job));
            }

            try
            {
                stored += await db.SaveChangesAsync(ct);
                await NotifyAsync(cv.UserId, created, ct);
            }
            catch (DbUpdateException ex)
            {
                // Another worker stored some of the same results first (unique index). Safe to skip.
                logger.LogInformation("Duplicate match results skipped ({ErrorType})", ex.GetType().Name);
                foreach (var e in db.JobMatchResults.Local.Where(r => r.Id == 0).ToList())
                    db.JobMatchResults.Entry(e).State = EntityState.Detached;
            }

            rescored += await RescoreOutdatedAsync(cv.UserId, profileId, data, prefs, ct);
        }

        logger.LogInformation("Matching finished: {Users} users, {Evaluated} evaluated, {Stored} stored, {Rescored} rescored",
            users, evaluated, stored, rescored);
        return new MatchRunSummary(users, evaluated, stored, rescored);
    }

    public const int MaxNotificationsPerUserPerRun = 10;

    /// <summary>
    /// One in-app notification per new match that reaches the minimum score of the profile it was scored against.
    /// A user never gets two for the same job (unique index), and one run sends at most a few plus a summary,
    /// so a first run over many jobs cannot flood them. Re-scored old results never notify.
    /// </summary>
    private async Task NotifyAsync(string userId, List<(JobMatchResult Row, int Threshold, Job Job)> created, CancellationToken ct)
    {
        var hits = created.Where(c => c.Row.Id != 0 && c.Row.MatchScore >= Math.Clamp(c.Threshold, 1, 100))
            .OrderByDescending(c => c.Row.MatchScore).ToList();
        if (hits.Count == 0) return;

        var jobIds = hits.Select(h => h.Job.Id).ToList();
        var already = (await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId && n.Type == NotificationType.MatchThreshold && n.JobId != null && jobIds.Contains(n.JobId.Value))
            .Select(n => n.JobId!.Value).ToListAsync(ct)).ToHashSet();
        hits = hits.Where(h => !already.Contains(h.Job.Id)).ToList();
        if (hits.Count == 0) return;

        foreach (var h in hits.Take(MaxNotificationsPerUserPerRun))
            db.Notifications.Add(new Notification
            {
                UserId = userId, Type = NotificationType.MatchThreshold, JobId = h.Job.Id, MatchResultId = h.Row.Id,
                Title = $"New match {h.Row.MatchScore}%: {Clip(h.Job.Title, 150)}",
                Message = Clip(string.Join(" · ", new[] { h.Job.CompanyName, h.Job.Location }.Where(x => !string.IsNullOrWhiteSpace(x))), 500)
            });
        if (hits.Count > MaxNotificationsPerUserPerRun)
            db.Notifications.Add(new Notification
            {
                UserId = userId, Type = NotificationType.System,
                Title = $"{hits.Count - MaxNotificationsPerUserPerRun} more jobs reached your match threshold",
                Message = "Open Matches to see them all."
            });

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex)
        {
            logger.LogInformation("Duplicate notifications skipped ({ErrorType})", ex.GetType().Name);
            foreach (var e in db.Notifications.Local.Where(n => n.Id == 0).ToList()) db.Notifications.Entry(e).State = EntityState.Detached;
        }
    }

    private static string Clip(string s, int max) => s.Length > max ? s[..max] : s;

    /// <summary>
    /// Brings results made with an older scoring method up to date. The row is updated in place, so anything that points at
    /// it (an application) keeps working.
    /// </summary>
    private async Task<int> RescoreOutdatedAsync(
        string userId, int profileId, CvData data, List<UserJobPreference> prefs, CancellationToken ct)
    {
        var marker = $"\"scoringVersion\":{CurrentScoringVersion}";
        var outdated = await db.JobMatchResults.Include(r => r.Job)
            .Where(r => r.UserId == userId && r.CVProfileId == profileId && (r.DetailsJson == null || !r.DetailsJson.Contains(marker)))
            .OrderByDescending(r => r.CreatedAt).Take(MaxRescoresPerUserPerRun).ToListAsync(ct);
        if (outdated.Count == 0) return 0;

        foreach (var row in outdated)
        {
            ct.ThrowIfCancellationRequested();
            var dto = ToDto(row.Job);
            var prefId = ReadDetails(row.DetailsJson)?.PreferenceId;
            var pref = prefs.FirstOrDefault(p => p.Id == prefId) ?? BestProfile(prefs, data, dto);
            Apply(row, await matcher.MatchAsync(data, dto, pref, ct), pref.Id);
        }
        await db.SaveChangesAsync(ct);
        return outdated.Count;
    }

    private UserJobPreference BestProfile(List<UserJobPreference> candidates, CvData data, JobDto dto) =>
        candidates.OrderByDescending(p => DeterministicScorer.Score(data, dto, p).OverallWith(_s.Weights)).First();

    private void Apply(JobMatchResult row, MatchOutcome outcome, int preferenceId)
    {
        row.MatchScore = outcome.Score;
        row.MatchingSkillsJson = JsonSerializer.Serialize(outcome.MatchingSkills);
        row.MissingSkillsJson = JsonSerializer.Serialize(outcome.MissingSkills);
        row.Explanation = outcome.Explanation;
        row.DetailsJson = JsonSerializer.Serialize(new StoredDetails(
            outcome.Details, outcome.ExperienceCompatibility, outcome.LocationCompatibility, preferenceId)
        {
            EducationCompatibility = outcome.EducationCompatibility,
            ExperienceMatch = outcome.ExperienceMatch,
            LocationMatch = outcome.LocationMatch,
            Recommendation = outcome.Recommendation,
            Weights = _s.Weights          // the weights this score was made with
        }, Web);
    }

    public record StoredDetails(MatchDetails Scores, string ExperienceCompatibility, string LocationCompatibility, int PreferenceId)
    {
        public string? EducationCompatibility { get; init; }
        public bool? ExperienceMatch { get; init; }
        public bool? LocationMatch { get; init; }
        public string? Recommendation { get; init; }
        public MatchWeights? Weights { get; init; }
    }

    public static StoredDetails? ReadDetails(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<StoredDetails>(json, Web); }
        catch (JsonException) { return null; }
    }

    private static JobDto ToDto(Job j) => new()
    {
        Source = j.Source, ExternalId = j.ExternalId, Title = j.Title, CompanyName = j.CompanyName,
        Description = j.Description, Location = j.Location, EmploymentType = j.EmploymentType,
        WorkMode = j.WorkMode, JobUrl = j.JobUrl, PublishedAt = j.PublishedAt
    };
}
