using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace JobHunter.Tests;

public class DeterministicScorerTests
{
    private static CvData Cv() => new()
    {
        TechnicalSkills = { "C#", "ASP.NET Core", "Microsoft SQL Server", "Docker" },
        Skills = { "Teamwork" },
        TotalExperienceYears = 5,
        PreferredJobTitles = { "Backend Engineer" },
        PreviousPositions = { new CvPosition { Title = "Software Engineer" } }
    };

    private static JobDto Job(string title, string desc, string? loc = "Cairo, Egypt", WorkMode wm = WorkMode.Any) =>
        new() { Source = "S", Title = title, Description = desc, Location = loc, WorkMode = wm };

    private static UserJobPreference Pref(string? kw = null, string? excl = null, string? loc = "Egypt", WorkMode wm = WorkMode.Any) =>
        new() { JobTitle = "Backend Engineer", Keywords = kw, ExcludedKeywords = excl, PreferredLocation = loc, WorkMode = wm };

    [Fact]
    public void Strong_match_scores_high_and_lists_skills()
    {
        var r = DeterministicScorer.Score(Cv(), Job("Senior Backend Engineer", "We use C#, SQL Server and Docker. 3+ years of experience."), Pref("C#"));
        Assert.True(r.Overall >= 85, $"score {r.Overall}");
        Assert.Contains("C#", r.Matching);
        Assert.Contains("Docker", r.Matching);
        Assert.Empty(r.Missing);
    }

    [Fact]
    public void Missing_skills_lower_technical_score()
    {
        var r = DeterministicScorer.Score(Cv(), Job("Backend Engineer", "Requires C#, Kubernetes, Terraform, Kafka and AWS."), Pref());
        Assert.Contains("kubernetes", r.Missing);
        Assert.Contains("kafka", r.Missing);
        Assert.True(r.Technical < 40);
    }

    [Fact]
    public void Java_does_not_match_javascript()
    {
        Assert.False(DeterministicScorer.ContainsTerm("we use javascript", "java"));
        Assert.True(DeterministicScorer.ContainsTerm("we use c# daily", "c#"));
    }

    [Theory]
    [InlineData("5+ years of professional software experience", 5)]
    [InlineData("minimum 3 years experience required", 3)]
    [InlineData("you have 8+ years", 8)]
    [InlineData("no requirement here", null)]
    public void Parses_required_years(string text, int? expected) =>
        Assert.Equal((decimal?)expected, DeterministicScorer.ParseRequiredYears(text));

    [Fact]
    public void Too_little_experience_is_reported()
    {
        var r = DeterministicScorer.Score(Cv(), Job("Backend Engineer", "10+ years of experience with C#"), Pref());
        Assert.Equal(50, r.Experience);
        Assert.StartsWith("Below", r.ExperienceCompat);
    }

    [Fact]
    public void Excluded_keyword_forces_zero()
    {
        var r = DeterministicScorer.Score(Cv(), Job("Backend Engineer", "C# role, on call weekends"), Pref(excl: "on call"));
        Assert.True(r.Excluded);
        Assert.Equal(0, r.Overall);
    }

    [Fact]
    public void Remote_job_ignores_location()
    {
        var r = DeterministicScorer.Score(Cv(), Job("Backend Engineer", "C#", "Berlin", WorkMode.Remote), Pref(loc: "Cairo"));
        Assert.Equal(100, r.Location);
    }

    [Fact]
    public void Is_deterministic() =>
        Assert.Equal(
            DeterministicScorer.Score(Cv(), Job("Backend Engineer", "C# SQL"), Pref()).Overall,
            DeterministicScorer.Score(Cv(), Job("Backend Engineer", "C# SQL"), Pref()).Overall);
}

public class AiBlendTests
{
    private static CvData Cv() => new() { TechnicalSkills = { "C#" }, TotalExperienceYears = 4 };
    private static DeterministicScorer.Result Det(int t = 50, int e = 50, int resp = 50, int l = 50, int edu = 50, bool excluded = false) =>
        new(t, e, resp, l, edu, new() { "C#" }, new() { "kafka" }, new() { "c#", "kafka" }, null, "x", "y", "z", excluded, true, true);

    [Fact]
    public void Ai_cannot_move_a_criterion_more_than_the_allowed_deviation()
    {
        var ai = new AiMatchAssessment { TechnicalScore = 100, ExperienceScore = 100, ResponsibilitiesScore = 100, LocationScore = 100, EducationScore = 100 };
        var o = JobMatchingService.Combine(Det(), ai, Cv());
        // max per criterion: 0.6*50 + 0.4*(50+25) = 60
        Assert.Equal(60, o.Details.Technical);
        Assert.Equal(60, o.Score);
        Assert.True(o.Details.UsedAi);
    }

    [Fact]
    public void Garbage_ai_values_are_sanitized()
    {
        var ai = new AiMatchAssessment { TechnicalScore = double.NaN, ExperienceScore = -500, ResponsibilitiesScore = 9999, LocationScore = 50, EducationScore = double.PositiveInfinity };
        var o = JobMatchingService.Combine(Det(), ai, Cv());
        Assert.InRange(o.Score, 0, 100);
    }

    [Fact]
    public void Ai_cannot_claim_skills_the_cv_lacks()
    {
        var ai = new AiMatchAssessment { MatchingSkills = { "C#", "Quantum Computing" }, MissingSkills = { "C#", "Go" } };
        var o = JobMatchingService.Combine(Det(), ai, Cv());
        Assert.DoesNotContain("Quantum Computing", o.MatchingSkills);
        Assert.Contains("C#", o.MatchingSkills);
        Assert.DoesNotContain("C#", o.MissingSkills);
        Assert.Contains("Go", o.MissingSkills);
    }

    [Fact]
    public void Without_ai_score_is_pure_weighted_sum()
    {
        var o = JobMatchingService.Combine(Det(100, 0, 0, 0, 0), null, Cv());
        Assert.Equal(40, o.Score);                 // technical skills count for 40 by default
        Assert.False(o.Details.UsedAi);
    }

    [Fact]
    public void Excluded_is_zero_even_with_ai() =>
        Assert.Equal(0, JobMatchingService.Combine(Det(100, 100, 100, 100, 100, excluded: true), new AiMatchAssessment { TechnicalScore = 100 }, Cv()).Score);

    [Fact]
    public void Default_weights_are_the_specified_40_25_20_10_5()
    {
        var w = MatchWeights.Default;
        Assert.Equal(new double[] { 40, 25, 20, 10, 5 }, new[] { w.Technical, w.Experience, w.Responsibilities, w.Location, w.Education });
        Assert.Equal(100, w.Normalized().Technical + w.Normalized().Experience + w.Normalized().Responsibilities + w.Normalized().Location + w.Normalized().Education, 6);
    }
}

public class MatchRunTests
{
    private class CountingMatcher : IJobMatchingService
    {
        public int Calls;
        public Task<MatchOutcome> MatchAsync(CvData cv, JobDto job, UserJobPreference? p, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new MatchOutcome(77, new[] { "C#" }, Array.Empty<string>(), "e", "l", "ex",
                new MatchDetails(70, 70, 70, 70, 70, false, null) { ScoringVersion = 2 }));
        }
    }

    [Fact]
    public async Task Scores_relevant_jobs_once_and_is_idempotent()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var cv = new UserCV { UserId = "u", FileName = "a.pdf", FilePath = "p", FileType = "pdf", IsActive = true };
        cv.Profile = new CVProfile { ExtractedDataJson = JsonSerializer.Serialize(new CvData { TechnicalSkills = { "C#" } }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        db.UserCVs.Add(cv);
        db.UserJobPreferences.Add(new UserJobPreference { UserId = "u", JobTitle = "Backend Engineer", IsActive = true });
        db.Jobs.Add(new Job { Source = "S", ExternalId = "1", Title = "Backend Engineer", ContentHash = "h1" });
        db.Jobs.Add(new Job { Source = "S", ExternalId = "2", Title = "Chef", ContentHash = "h2" });         // irrelevant
        db.Jobs.Add(new Job { Source = "S", ExternalId = "3", Title = "Backend Engineer", ContentHash = "h3", DiscoveredAt = DateTime.UtcNow.AddDays(-60) }); // too old
        await db.SaveChangesAsync();

        var matcher = new CountingMatcher();
        var svc = new MatchRunService(db, matcher, NullLogger<MatchRunService>.Instance);

        var first = await svc.RunAsync();
        var second = await svc.RunAsync();

        Assert.Equal(1, first.Stored);
        Assert.Equal(0, second.Stored);
        Assert.Equal(1, matcher.Calls);
        Assert.Equal(77, (await db.JobMatchResults.SingleAsync()).MatchScore);
    }
}
