using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;

namespace JobHunter.Application.Matching;

/// <summary>Per-criterion scores, each 0-100, before weighting.</summary>
public record MatchDetails(
    int Technical, int Experience, int Requirements, int Title, int LocationWorkMode,
    bool UsedAi, decimal? RequiredYears);

public record MatchOutcome(
    int Score,
    IReadOnlyList<string> MatchingSkills,
    IReadOnlyList<string> MissingSkills,
    string ExperienceCompatibility,
    string LocationCompatibility,
    string Explanation,
    MatchDetails Details);

public interface IJobMatchingService
{
    /// <summary>Scores one job against one CV. <paramref name="preference"/> may be null (neutral defaults).</summary>
    Task<MatchOutcome> MatchAsync(CvData cv, JobDto job, UserJobPreference? preference, CancellationToken ct = default);
}

public static class MatchWeights
{
    public const double Technical = 0.35, Experience = 0.20, Requirements = 0.20, Title = 0.15, Location = 0.10;

    public static int Overall(int technical, int experience, int requirements, int title, int location) =>
        (int)Math.Round(technical * Technical + experience * Experience + requirements * Requirements +
                        title * Title + location * Location);
}
