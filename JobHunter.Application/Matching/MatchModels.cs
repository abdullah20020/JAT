using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;

namespace JobHunter.Application.Matching;

/// <summary>
/// Per-criterion scores, each 0-100, before weighting. <see cref="ScoringVersion"/> 2 uses the five criteria below;
/// version 1 (older results) used skills, experience, requirements, title and location, kept here only to display them.
/// </summary>
public record MatchDetails(int Technical, int Experience, int Responsibilities, int Location, int Education, bool UsedAi, decimal? RequiredYears)
{
    public int ScoringVersion { get; init; } = 1;
    // Version 1 only:
    public int? Requirements { get; init; }
    public int? Title { get; init; }
    public int? LocationWorkMode { get; init; }
}

public record MatchOutcome(
    int Score,
    IReadOnlyList<string> MatchingSkills,
    IReadOnlyList<string> MissingSkills,
    string ExperienceCompatibility,
    string LocationCompatibility,
    string Explanation,
    MatchDetails Details,
    bool ExperienceMatch = true,
    bool LocationMatch = true,
    string Recommendation = "",
    string EducationCompatibility = "");

public interface IJobMatchingService
{
    /// <summary>Scores one job against one CV. <paramref name="preference"/> may be null (neutral defaults).</summary>
    Task<MatchOutcome> MatchAsync(CvData cv, JobDto job, UserJobPreference? preference, CancellationToken ct = default);
}

/// <summary>How much each criterion counts. Any positive numbers work: they are scaled to add up to 100.</summary>
public class MatchWeights
{
    public double Technical { get; set; } = 40;
    public double Experience { get; set; } = 25;
    public double Responsibilities { get; set; } = 20;
    public double Location { get; set; } = 10;
    public double Education { get; set; } = 5;

    public static MatchWeights Default => new();

    /// <summary>The weights scaled to sum to 100. Invalid settings (negative, not a number, all zero) fall back to the defaults.</summary>
    public MatchWeights Normalized()
    {
        double[] v = { Technical, Experience, Responsibilities, Location, Education };
        var sum = v.Sum();
        if (v.Any(x => double.IsNaN(x) || double.IsInfinity(x) || x < 0) || sum <= 0) return Default;
        return new MatchWeights
        {
            Technical = Technical / sum * 100, Experience = Experience / sum * 100, Responsibilities = Responsibilities / sum * 100,
            Location = Location / sum * 100, Education = Education / sum * 100
        };
    }

    public int Overall(int technical, int experience, int responsibilities, int location, int education)
    {
        var w = Normalized();
        return (int)Math.Round((technical * w.Technical + experience * w.Experience + responsibilities * w.Responsibilities +
                                location * w.Location + education * w.Education) / 100.0);
    }
}

/// <summary>Tunable scoring settings (the "Matching" section of appsettings.json).</summary>
public class MatchingSettings
{
    public MatchWeights Weights { get; set; } = new();
    /// <summary>The most points the AI may move a criterion away from the rule-based score.</summary>
    public int MaxAiDeviation { get; set; } = 25;
    /// <summary>How much of each blended criterion comes from the rules (the rest from the AI).</summary>
    public double DeterministicShare { get; set; } = 0.6;
    public int RecommendAt { get; set; } = 80;
    public int ConsiderAt { get; set; } = 60;

    /// <summary>A copy with every value forced into a sane range, so a bad setting cannot break scoring.</summary>
    public MatchingSettings Validated()
    {
        var recommend = Math.Clamp(RecommendAt, 1, 100);
        return new MatchingSettings
        {
            Weights = (Weights ?? new()).Normalized(),
            MaxAiDeviation = Math.Clamp(MaxAiDeviation, 0, 50),
            DeterministicShare = double.IsNaN(DeterministicShare) ? 0.6 : Math.Clamp(DeterministicShare, 0.3, 1.0),
            RecommendAt = recommend,
            ConsiderAt = Math.Clamp(ConsiderAt, 0, recommend)
        };
    }

    public string RecommendationFor(int score, bool excluded) =>
        excluded || score < ConsiderAt ? "Not recommended" : score >= RecommendAt ? "Recommended" : "Consider";
}
