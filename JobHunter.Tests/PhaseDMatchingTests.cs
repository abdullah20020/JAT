using System.Text.Json;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JobHunter.Tests;

public class MatchWeightsAndSettingsTests
{
    [Fact]
    public void Defaults_are_40_25_20_10_5()
    {
        var w = MatchWeights.Default;
        Assert.Equal(new double[] { 40, 25, 20, 10, 5 }, new[] { w.Technical, w.Experience, w.Responsibilities, w.Location, w.Education });
        Assert.Equal(100, w.Overall(100, 100, 100, 100, 100));
        Assert.Equal(0, w.Overall(0, 0, 0, 0, 0));
        Assert.Equal(40, w.Overall(100, 0, 0, 0, 0));
        Assert.Equal(5, w.Overall(0, 0, 0, 0, 100));
    }

    [Fact]
    public void Any_positive_numbers_are_scaled_to_a_hundred()
    {
        var w = new MatchWeights { Technical = 4, Experience = 1, Responsibilities = 0, Location = 0, Education = 0 };
        Assert.Equal(80, w.Overall(100, 0, 0, 0, 0));
        Assert.Equal(20, w.Overall(0, 100, 0, 0, 0));
    }

    [Theory]
    [InlineData(-1, 25, 20, 10, 5)]
    [InlineData(0, 0, 0, 0, 0)]
    [InlineData(double.NaN, 25, 20, 10, 5)]
    public void Bad_weights_fall_back_to_the_defaults(double t, double e, double r, double l, double ed)
    {
        var w = new MatchWeights { Technical = t, Experience = e, Responsibilities = r, Location = l, Education = ed };
        Assert.Equal(40, w.Overall(100, 0, 0, 0, 0));
    }

    [Fact]
    public void Settings_are_clamped_to_safe_ranges()
    {
        var s = new MatchingSettings { MaxAiDeviation = 999, DeterministicShare = 5, RecommendAt = 80, ConsiderAt = 95 }.Validated();
        Assert.Equal(50, s.MaxAiDeviation);
        Assert.Equal(1.0, s.DeterministicShare);
        Assert.Equal(80, s.ConsiderAt);                          // cannot be above RecommendAt

        var low = new MatchingSettings { MaxAiDeviation = -5, DeterministicShare = 0, RecommendAt = 500 }.Validated();
        Assert.Equal(0, low.MaxAiDeviation);
        Assert.Equal(0.3, low.DeterministicShare);               // the rules always keep a say
        Assert.Equal(100, low.RecommendAt);
    }

    [Theory]
    [InlineData(95, false, "Recommended")]
    [InlineData(80, false, "Recommended")]
    [InlineData(79, false, "Consider")]
    [InlineData(60, false, "Consider")]
    [InlineData(59, false, "Not recommended")]
    [InlineData(95, true, "Not recommended")]                    // an excluded keyword always wins
    public void Recommendation_follows_the_thresholds(int score, bool excluded, string expected) =>
        Assert.Equal(expected, new MatchingSettings().RecommendationFor(score, excluded));

    [Fact]
    public void Thresholds_are_configurable() =>
        Assert.Equal("Recommended", new MatchingSettings { RecommendAt = 70, ConsiderAt = 50 }.Validated().RecommendationFor(72, false));

    // ---------------- settings really drive the blend ----------------

    private static DeterministicScorer.Result Det(int t, int e, int r, int l, int ed) =>
        new(t, e, r, l, ed, new() { "C#" }, new(), new(), null, "x", "y", "z", false, true, true);

    private static readonly CvData Cv = new() { ProgrammingLanguages = { "C#" } };

    [Fact]
    public void Custom_weights_change_the_final_score()
    {
        var det = Det(100, 0, 0, 0, 0);
        Assert.Equal(40, JobMatchingService.Combine(det, null, Cv).Score);
        var skillsOnly = new MatchingSettings { Weights = new MatchWeights { Technical = 1, Experience = 0, Responsibilities = 0, Location = 0, Education = 0 } };
        Assert.Equal(100, JobMatchingService.Combine(det, null, Cv, skillsOnly).Score);
    }

    [Fact]
    public void The_ai_bound_is_configurable()
    {
        var ai = new AiMatchAssessment { TechnicalScore = 100, ExperienceScore = 100, ResponsibilitiesScore = 100, LocationScore = 100, EducationScore = 100 };
        var det = Det(50, 50, 50, 50, 50);
        Assert.Equal(60, JobMatchingService.Combine(det, ai, Cv).Score);                                            // default: +25 max, 40% share
        Assert.Equal(50, JobMatchingService.Combine(det, ai, Cv, new MatchingSettings { MaxAiDeviation = 0 }).Score);   // AI cannot move anything
        Assert.Equal(50, JobMatchingService.Combine(det, ai, Cv, new MatchingSettings { DeterministicShare = 1.0 }).Score); // AI ignored
    }

    [Fact]
    public void Outcome_carries_the_spec_fields()
    {
        var o = JobMatchingService.Combine(Det(100, 100, 100, 100, 100), null, Cv);
        Assert.Equal(100, o.Score);
        Assert.Equal("Recommended", o.Recommendation);
        Assert.True(o.ExperienceMatch);
        Assert.True(o.LocationMatch);
        Assert.Equal(2, o.Details.ScoringVersion);
        Assert.Equal("z", o.EducationCompatibility);
    }
}

public class EducationAndFlagsTests
{
    private static CvData Cv(string? edu = "BSc Computer Science, Cairo University", decimal years = 5) =>
        new() { Education = edu is null ? new() : new() { edu }, TotalExperienceYears = years, ProgrammingLanguages = { "C#" } };

    private static JobDto Job(string desc, string title = "Backend Developer", string? loc = "Cairo, Egypt", WorkMode wm = WorkMode.Any) =>
        new() { Source = "S", Title = title, Description = desc, Location = loc, WorkMode = wm };

    private static UserJobPreference Pref(string loc = "Egypt", WorkMode wm = WorkMode.Any) =>
        new() { JobTitle = "Backend Developer", PreferredLocation = loc, WorkMode = wm };

    [Theory]
    [InlineData("Bachelor's degree in Computer Science required", 1.0)]
    [InlineData("B.Sc. in engineering or a related field", 1.0)]
    [InlineData("Master's degree preferred", 0.5)]                       // one level above the CV
    [InlineData("MBA required", 0.5)]
    [InlineData("PhD in machine learning", 0.2)]                         // two levels above
    [InlineData("We build things with C#", 0.8)]                         // no requirement stated
    [InlineData("Master Data Management experience", 0.8)]               // "master" alone is not a degree
    public void Education_is_scored_against_the_degree_the_job_asks_for(string description, double expected) =>
        Assert.Equal(expected, DeterministicScorer.EducationScore(description.ToLowerInvariant(), Cv()).Ratio);

    [Fact]
    public void Equivalent_experience_softens_a_missing_level()
    {
        const string text = "master's degree or equivalent practical experience";
        Assert.Equal(0.7, DeterministicScorer.EducationScore(text, Cv()).Ratio);
        Assert.Equal(0.5, DeterministicScorer.EducationScore("phd or equivalent experience", Cv()).Ratio);
    }

    [Fact]
    public void A_higher_degree_than_asked_still_meets_it() =>
        Assert.Equal(1.0, DeterministicScorer.EducationScore("bachelor's degree", Cv("MSc Data Science")).Ratio);

    [Fact]
    public void A_cv_without_a_degree_gets_a_neutral_half_when_one_is_asked_for()
    {
        var (ratio, note) = DeterministicScorer.EducationScore("bachelor's degree required", Cv(edu: null));
        Assert.Equal(0.5, ratio);
        Assert.Contains("no degree found", note);
    }

    [Fact]
    public void Experience_match_flag_follows_the_required_years()
    {
        Assert.True(DeterministicScorer.Score(Cv(years: 5), Job("3+ years of experience"), Pref()).ExperienceMet);
        Assert.False(DeterministicScorer.Score(Cv(years: 2), Job("8+ years of experience"), Pref()).ExperienceMet);
        Assert.True(DeterministicScorer.Score(Cv(years: 0), Job("no requirement"), Pref()).ExperienceMet);
    }

    [Fact]
    public void Location_match_flag_follows_place_and_work_mode()
    {
        Assert.True(DeterministicScorer.Score(Cv(), Job("x", loc: "Cairo, Egypt"), Pref("Egypt")).LocationMet);
        Assert.False(DeterministicScorer.Score(Cv(), Job("x", loc: "Berlin, Germany"), Pref("Egypt")).LocationMet);
        Assert.True(DeterministicScorer.Score(Cv(), Job("x", loc: "Berlin", wm: WorkMode.Remote), Pref("Egypt")).LocationMet);
        Assert.False(DeterministicScorer.Score(Cv(), Job("x", loc: "Cairo, Egypt", wm: WorkMode.OnSite), Pref("Egypt", WorkMode.Remote)).LocationMet);
    }

    [Fact]
    public void Responsibilities_reward_a_job_title_that_matches_the_candidates_roles()
    {
        var cv = Cv();
        cv.PreviousPositions.Add(new CvPosition { Title = "Backend Developer" });
        var fit = DeterministicScorer.Score(cv, Job("C# APIs", title: "Backend Developer"), Pref());
        var offTrack = DeterministicScorer.Score(cv, Job("C# APIs", title: "Marketing Manager"), Pref());
        Assert.True(fit.Responsibilities > offTrack.Responsibilities);
    }

    [Fact]
    public void A_strong_candidate_is_recommended_and_a_poor_one_is_not()
    {
        var strong = new CvData
        {
            ProgrammingLanguages = { "C#" }, Frameworks = { "ASP.NET Core" }, TechnicalSkills = { "SQL Server", "Docker" },
            Education = { "BSc Computer Science" }, TotalExperienceYears = 6,
            PreviousPositions = { new CvPosition { Title = "Backend Developer" } }
        };
        var job = Job("Backend Developer using C#, ASP.NET Core, SQL Server and Docker. 4+ years of experience. Bachelor's degree.");
        var good = JobMatchingService.Combine(DeterministicScorer.Score(strong, job, Pref()), null, strong);
        Assert.True(good.Score >= 80, $"score {good.Score}");
        Assert.Equal("Recommended", good.Recommendation);

        var weak = new CvData { TechnicalSkills = { "Photoshop" }, TotalExperienceYears = 1 };
        var bad = JobMatchingService.Combine(DeterministicScorer.Score(weak, job, Pref("Germany")), null, weak);
        Assert.True(bad.Score < 60, $"score {bad.Score}");
        Assert.Equal("Not recommended", bad.Recommendation);
        Assert.False(bad.ExperienceMatch);
        Assert.False(bad.LocationMatch);
    }
}

public class StoredDetailsAndRescoringTests
{
    private class NoLlm : ILlmClient
    {
        public bool IsConfigured => false;
        public Task<string> CompleteAsync(string s, string u, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    // What a version-1 result stored before this phase looked like.
    private const string LegacyJson = """
        {"scores":{"technical":80,"experience":70,"requirements":60,"title":50,"locationWorkMode":100,"usedAi":false,"requiredYears":null},
         "experienceCompatibility":"e","locationCompatibility":"l","preferenceId":7}
        """;

    [Fact]
    public void Old_stored_results_still_read_and_are_marked_version_1()
    {
        var d = MatchRunService.ReadDetails(LegacyJson)!;
        Assert.Equal(1, d.Scores.ScoringVersion);
        Assert.Equal(60, d.Scores.Requirements);
        Assert.Equal(50, d.Scores.Title);
        Assert.Equal(100, d.Scores.LocationWorkMode);
        Assert.Equal(7, d.PreferenceId);
        Assert.Null(d.Recommendation);
        Assert.Null(d.Weights);
    }

    private static async Task<(AppDbContext Db, List<JobMatchResult> Rows)> SeedOutdated(int count)
    {
        var db = NewDb();
        db.UserCVs.Add(new UserCV
        {
            UserId = "u", FileName = "a.pdf", FilePath = "p", FileType = "pdf", IsActive = true,
            Profile = new CVProfile
            {
                ExtractedDataJson = JsonSerializer.Serialize(
                    new CvData { ProgrammingLanguages = { "C#" }, TotalExperienceYears = 5, Education = { "BSc Computer Science" } },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
            }
        });
        var pref = new UserJobPreference { UserId = "u", JobTitle = "Backend Developer", IsActive = true };
        db.UserJobPreferences.Add(pref);
        var jobs = Enumerable.Range(1, count).Select(i => new Job
        {
            Source = "S", ExternalId = $"{i}", Title = "Backend Developer", Description = "C# role", ContentHash = $"h{i}",
            DiscoveredAt = DateTime.UtcNow.AddDays(-60)          // too old to be picked up as new: only rescoring touches them
        }).ToList();
        db.Jobs.AddRange(jobs);
        await db.SaveChangesAsync();

        var profileId = (await db.CVProfiles.SingleAsync()).Id;
        var rows = jobs.Select(j => new JobMatchResult
        {
            UserId = "u", JobId = j.Id, CVProfileId = profileId, MatchScore = 11,
            MatchingSkillsJson = "[]", MissingSkillsJson = "[]", Explanation = "old", DetailsJson = LegacyJson
        }).ToList();
        db.JobMatchResults.AddRange(rows);
        await db.SaveChangesAsync();
        return (db, rows);
    }

    private static MatchRunService Service(AppDbContext db) =>
        new(db, new JobMatchingService(new NoLlm(), NullLogger<JobMatchingService>.Instance), NullLogger<MatchRunService>.Instance);

    [Fact]
    public async Task Outdated_results_are_rescored_in_place_keeping_their_ids()
    {
        var (db, rows) = await SeedOutdated(3);
        var ids = rows.Select(r => r.Id).OrderBy(i => i).ToList();

        var run = await Service(db).RunAsync();

        Assert.Equal(3, run.Rescored);
        var after = await db.JobMatchResults.OrderBy(r => r.Id).ToListAsync();
        Assert.Equal(ids, after.Select(r => r.Id));                              // same rows: applications keep pointing at them
        Assert.All(after, r =>
        {
            Assert.NotEqual(11, r.MatchScore);
            Assert.NotEqual("old", r.Explanation);
            var d = MatchRunService.ReadDetails(r.DetailsJson)!;
            Assert.Equal(2, d.Scores.ScoringVersion);
            Assert.False(string.IsNullOrEmpty(d.Recommendation));
            Assert.NotNull(d.Weights);
        });
    }

    [Fact]
    public async Task Rescoring_is_done_once_and_is_capped_per_run()
    {
        var (db, _) = await SeedOutdated(MatchRunService.MaxRescoresPerUserPerRun + 5);
        var svc = Service(db);

        Assert.Equal(MatchRunService.MaxRescoresPerUserPerRun, (await svc.RunAsync()).Rescored);
        Assert.Equal(5, (await svc.RunAsync()).Rescored);
        Assert.Equal(0, (await svc.RunAsync()).Rescored);                         // nothing left, nothing repeated
        Assert.Equal(MatchRunService.MaxRescoresPerUserPerRun + 5, await db.JobMatchResults.CountAsync());
    }

    [Fact]
    public async Task Stored_details_record_the_weights_used_and_the_spec_fields()
    {
        var (db, _) = await SeedOutdated(1);
        var custom = new MatchingSettings { Weights = new MatchWeights { Technical = 10, Experience = 10, Responsibilities = 10, Location = 10, Education = 10 } };
        var svc = new MatchRunService(db, new JobMatchingService(new NoLlm(), NullLogger<JobMatchingService>.Instance, custom),
            NullLogger<MatchRunService>.Instance, custom);
        await svc.RunAsync();

        var d = MatchRunService.ReadDetails((await db.JobMatchResults.SingleAsync()).DetailsJson)!;
        Assert.Equal(20, d.Weights!.Technical, 6);                               // 10 of 50 -> 20 each
        Assert.NotNull(d.ExperienceMatch);
        Assert.NotNull(d.LocationMatch);
        Assert.False(string.IsNullOrEmpty(d.EducationCompatibility));
    }
}
