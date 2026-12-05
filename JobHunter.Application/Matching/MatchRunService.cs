using System.Text.Json;
using JobHunter.Application.Abstractions;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Matching;

public record MatchRunSummary(int Users, int Evaluated, int Stored);

/// <summary>
/// For every user with an analyzed active CV and active search profiles, scores recently discovered jobs that
/// are relevant to a profile and have not been scored yet. Results are stored, never recalculated.
/// </summary>
public class MatchRunService(IAppDbContext db, IJobMatchingService matcher, ILogger<MatchRunService> logger)
{
    public const int LookbackDays = 14;
    public const int MaxJobsPerUserPerRun = 30;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public async Task<MatchRunSummary> RunAsync(CancellationToken ct = default)
    {
        var cvs = await db.UserCVs.AsNoTracking().Include(c => c.Profile)
            .Where(c => c.IsActive && c.Profile != null && !db.Users.Any(u => u.Id == c.UserId && !u.SearchEnabled)).ToListAsync(ct);

        int users = 0, evaluated = 0, stored = 0;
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
            foreach (var job in jobs)
            {
                if (count >= MaxJobsPerUserPerRun) break;
                var dto = ToDto(job);

                // Relevance gate: the job must fit at least one profile's title/keyword/location filter.
                var relevant = prefs.Where(p => JobFilter.Matches(dto, criteria[p.Id])).ToList();
                if (relevant.Count == 0 && leadSet.Contains(job.Id)) relevant = prefs;   // lead: skip the title gate
                if (relevant.Count == 0) continue;

                // Use the profile that scores best deterministically.
                var pref = relevant.OrderByDescending(p => DeterministicScorer.Score(data, dto, p).Overall).First();

                var outcome = await matcher.MatchAsync(data, dto, pref, ct);
                evaluated++; count++;

                db.JobMatchResults.Add(new JobMatchResult
                {
                    UserId = cv.UserId,
                    JobId = job.Id,
                    CVProfileId = profileId,
                    MatchScore = outcome.Score,
                    MatchingSkillsJson = JsonSerializer.Serialize(outcome.MatchingSkills),
                    MissingSkillsJson = JsonSerializer.Serialize(outcome.MissingSkills),
                    Explanation = outcome.Explanation,
                    DetailsJson = JsonSerializer.Serialize(new StoredDetails(
                        outcome.Details, outcome.ExperienceCompatibility, outcome.LocationCompatibility, pref.Id), Web)
                });
            }

            try { stored += await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex)
            {
                // Another worker stored some of the same results first (unique index). Safe to skip.
                logger.LogInformation("Duplicate match results skipped ({ErrorType})", ex.GetType().Name);
                foreach (var e in db.JobMatchResults.Local.Where(r => r.Id == 0).ToList())
                    db.JobMatchResults.Entry(e).State = EntityState.Detached;
            }
        }

        logger.LogInformation("Matching finished: {Users} users, {Evaluated} evaluated, {Stored} stored", users, evaluated, stored);
        return new MatchRunSummary(users, evaluated, stored);
    }

    public record StoredDetails(MatchDetails Scores, string ExperienceCompatibility, string LocationCompatibility, int PreferenceId);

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
