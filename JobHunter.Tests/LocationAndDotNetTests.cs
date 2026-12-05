using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;
using Xunit;

namespace JobHunter.Tests;

public class LocationAliasesTests
{
    private static bool Fits(string? job, params string[] wanted) => LocationAliases.Matches(job, wanted);

    [Theory]
    [InlineData("United Arab Emirates")]
    [InlineData("Dubai")]
    [InlineData("Dubai, United Arab Emirates")]
    [InlineData("Abu Dhabi, UAE")]
    [InlineData("Sharjah")]
    public void A_country_abbreviation_fits_the_country_name_and_its_cities(string jobLocation) =>
        Assert.True(Fits(jobLocation, "UAE"));

    [Theory]
    [InlineData("Egypt")]
    [InlineData("Cairo, EG")]
    [InlineData("Alexandria, Egypt")]
    [InlineData("New Cairo")]
    public void Egypt_fits_egyptian_places(string jobLocation) => Assert.True(Fits(jobLocation, "Egypt"));

    [Theory]
    [InlineData("Berlin, Germany")]
    [InlineData("Riyadh, Saudi Arabia")]
    [InlineData("Remote - Europe")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_places_do_not_fit(string? jobLocation) => Assert.False(Fits(jobLocation, "UAE", "Egypt"));

    [Fact]
    public void Either_of_several_wanted_places_is_enough() => Assert.True(Fits("Riyadh", "Egypt", "KSA"));

    [Fact]
    public void A_wanted_city_fits_its_own_name_and_a_country_wide_posting_but_not_a_different_city()
    {
        Assert.True(Fits("Dubai, UAE", "Dubai"));
        Assert.True(Fits("United Arab Emirates", "Dubai"));          // posting is for the whole country
        Assert.False(Fits("Abu Dhabi", "Dubai"));
        Assert.False(Fits("Alexandria, Egypt", "Cairo"));
        Assert.True(Fits("New Cairo, Egypt", "Cairo"));              // contains the wanted name
    }

    [Fact]
    public void Places_it_does_not_know_still_use_plain_text_matching()
    {
        Assert.True(Fits("Paris, France", "paris"));
        Assert.False(Fits("Lyon, France", "Paris"));
    }

    [Theory]
    [InlineData("ksa", "Riyadh")]
    [InlineData("Saudi Arabia", "Jeddah")]
    [InlineData("UK", "London")]
    [InlineData("Qatar", "Doha")]
    public void Other_gulf_and_common_countries_work_the_same_way(string wanted, string jobLocation) =>
        Assert.True(Fits(jobLocation, wanted));

    [Fact]
    public void Short_codes_only_match_as_whole_words()
    {
        Assert.False(Fits("Kuwait City", "UAE"));
        Assert.False(Fits("Dhaka", "KSA"));
    }

    // ------------- through the real filter and scorer -------------

    private static JobDto Job(string loc) => new() { Source = "S", Title = "Backend Developer", Description = "C#", Location = loc };

    [Fact]
    public void The_search_filter_accepts_a_job_whose_location_is_the_long_form_of_the_wanted_abbreviation()
    {
        var wanted = new JobSearchCriteria(new[] { "Backend Developer" }, Array.Empty<string>(), Array.Empty<string>(), "UAE, Egypt", WorkMode.Any);
        Assert.True(JobFilter.Matches(Job("Dubai, United Arab Emirates"), wanted));
        Assert.True(JobFilter.Matches(Job("Cairo, Egypt"), wanted));
        Assert.False(JobFilter.Matches(Job("Berlin, Germany"), wanted));
    }

    [Fact]
    public void The_scorer_counts_the_same_places_as_a_location_match()
    {
        var pref = new UserJobPreference { JobTitle = "Backend Developer", PreferredLocation = "UAE" };
        var cv = new CvData { ProgrammingLanguages = { "C#" } };
        var fit = DeterministicScorer.Score(cv, Job("Dubai, United Arab Emirates"), pref);
        var outside = DeterministicScorer.Score(cv, Job("Berlin, Germany"), pref);
        Assert.True(fit.LocationMet);
        Assert.StartsWith("Matches preferred location", fit.LocationCompat);
        Assert.False(outside.LocationMet);
    }
}

public class DotNetFamilyTests
{
    private static JobDto Job(string description) => new() { Source = "S", Title = "Backend Developer", Description = description };

    [Theory]
    [InlineData("C#")]
    [InlineData("ASP.NET Core")]
    [InlineData("Entity Framework")]
    [InlineData("Blazor")]
    public void A_job_that_asks_for_dotnet_is_not_missing_it_for_a_candidate_in_the_dotnet_family(string skill)
    {
        var cv = new CvData { TechnicalSkills = { skill } };
        var r = DeterministicScorer.Score(cv, Job("Experience with .NET and Docker."), null);
        Assert.DoesNotContain(".net", r.Missing);
        Assert.Contains("docker", r.Missing);              // genuinely missing things are still reported
    }

    [Fact]
    public void Without_any_dotnet_family_skill_dotnet_is_still_missing()
    {
        var cv = new CvData { ProgrammingLanguages = { "Python" } };
        var r = DeterministicScorer.Score(cv, Job("Experience with .NET."), null);
        Assert.Contains(".net", r.Missing);
    }

    [Fact]
    public void Dotnet_being_covered_improves_the_skills_score()
    {
        var withFamily = DeterministicScorer.Score(new CvData { ProgrammingLanguages = { "C#" } }, Job("We use .NET and Kubernetes."), null);
        var without = DeterministicScorer.Score(new CvData { ProgrammingLanguages = { "Python" } }, Job("We use .NET and Kubernetes."), null);
        Assert.True(withFamily.Technical > without.Technical || withFamily.Missing.Count < without.Missing.Count);
    }
}
