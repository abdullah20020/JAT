using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Jobs;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace JobHunter.Tests;

public class JobNormalizerTests
{
    [Fact]
    public void Strips_escaped_html_and_infers_fields()
    {
        var dto = new JobDto
        {
            Source = "Greenhouse", ExternalId = " x:1 ", Title = "  Senior   .NET Engineer ",
            Description = "&lt;p&gt;Fully remote &amp;amp; flexible.&lt;/p&gt;&lt;script&gt;x()&lt;/script&gt;&lt;p&gt;This is a full-time role&lt;/p&gt;",
            JobUrl = "javascript:alert(1)"
        };
        var n = JobNormalizer.Normalize(dto);
        Assert.Equal("Senior .NET Engineer", n.Title);
        Assert.Equal("x:1", n.ExternalId);
        Assert.DoesNotContain("<", n.Description);
        Assert.DoesNotContain("x()", n.Description);
        Assert.Equal(WorkMode.Remote, n.WorkMode);
        Assert.Equal(EmploymentType.FullTime, n.EmploymentType);
        Assert.Null(n.JobUrl);
    }

    [Fact]
    public void ContentHash_ignores_case_and_punctuation()
    {
        var a = new JobDto { Source = "S", Title = "Dev, Backend", CompanyName = "ACME", Location = "Cairo" };
        var b = new JobDto { Source = "S", Title = "dev backend", CompanyName = "acme", Location = "cairo!" };
        Assert.Equal(JobNormalizer.ContentHash(a), JobNormalizer.ContentHash(b));
    }
}

public class JobFilterTests
{
    private static JobSearchCriteria C(string titles, string? kw = null, string? excl = null, string? loc = null, WorkMode wm = WorkMode.Any) =>
        new(JobFilter.SplitList(titles), JobFilter.SplitList(kw), JobFilter.SplitList(excl), loc, wm);

    private static JobDto J(string title, string? desc = null, string? loc = null, WorkMode wm = WorkMode.Any) =>
        new() { Source = "S", Title = title, Description = desc, Location = loc, WorkMode = wm };

    [Fact] public void Title_words_must_all_match() => Assert.True(JobFilter.Matches(J("Senior Backend Engineer"), C("backend engineer")));
    [Fact] public void Unrelated_title_is_rejected() => Assert.False(JobFilter.Matches(J("Account Executive"), C("backend engineer")));
    [Fact] public void Excluded_keyword_rejects() => Assert.False(JobFilter.Matches(J("Backend Engineer", "PHP only"), C("backend", excl: "php")));
    [Fact] public void Keyword_in_description_matches() => Assert.True(JobFilter.Matches(J("Backend Engineer", "we use C# daily"), C("backend", kw: "c#, go")));
    [Fact] public void Location_mismatch_rejects() => Assert.False(JobFilter.Matches(J("Backend", loc: "Berlin"), C("backend", loc: "Cairo, Dubai")));
    [Fact] public void Remote_jobs_ignore_location() => Assert.True(JobFilter.Matches(J("Backend", loc: "Berlin", wm: WorkMode.Remote), C("backend", loc: "Cairo")));
    [Fact] public void Work_mode_mismatch_rejects() => Assert.False(JobFilter.Matches(J("Backend", wm: WorkMode.OnSite), C("backend", wm: WorkMode.Remote)));
}

public class JobIngestionTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Ingest_is_idempotent_and_dedups_by_id_and_hash()
    {
        using var db = NewDb();
        var svc = new JobIngestionService(db, NullLogger<JobIngestionService>.Instance);
        var withId = new JobDto { Source = "S", ExternalId = "1", Title = "Dev" };
        var noId1 = new JobDto { Source = "S", Title = "QA Engineer", CompanyName = "Acme", Location = "Cairo" };
        var noId2 = new JobDto { Source = "S", Title = "qa engineer", CompanyName = "ACME", Location = "Cairo" };

        Assert.Equal(2, await svc.IngestAsync(new[] { withId, withId, noId1, noId2 }));
        Assert.Equal(0, await svc.IngestAsync(new[] { withId, noId1 }));
        Assert.Equal(2, await db.Jobs.CountAsync());
    }
}

public class DiscoveryTests
{
    private class FakeSource(bool fail) : IJobSource
    {
        public string Name => fail ? "Broken" : "Fake";
        public Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria c, CancellationToken ct = default) =>
            fail ? throw new HttpRequestException("down")
                 : Task.FromResult<IReadOnlyList<JobDto>>(new[] { new JobDto { Source = "Fake", ExternalId = "a", Title = "Backend Dev" } });
        public Task<JobDto?> GetDetailsAsync(string id, CancellationToken ct = default) => Task.FromResult<JobDto?>(null);
    }

    [Fact]
    public async Task Failing_source_does_not_stop_other_sources()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.UserJobPreferences.Add(new() { UserId = "u", JobTitle = "Backend", IsActive = true });
        await db.SaveChangesAsync();

        var ingestion = new JobIngestionService(db, NullLogger<JobIngestionService>.Instance);
        var svc = new JobDiscoveryService(db, new IJobSource[] { new FakeSource(true), new FakeSource(false) }, ingestion, NullLogger<JobDiscoveryService>.Instance);

        var summary = await svc.DiscoverAsync();
        Assert.Equal(1, summary.FailedSources);
        Assert.Equal(1, summary.Stored);
    }
}

public class GreenhouseParseTests
{
    [Fact]
    public void Parses_board_json()
    {
        const string json = """{"jobs":[{"id":123,"title":"Engineer","company_name":"Acme","location":{"name":"Cairo"},"absolute_url":"https://x.test/1","first_published":"2026-01-02T03:04:05-05:00","content":"&lt;p&gt;Hi&lt;/p&gt;"},{"title":"no id"}]}""";
        var jobs = GreenhouseJobSource.Parse("acme", JsonDocument.Parse(json).RootElement);
        var j = Assert.Single(jobs);
        Assert.Equal("acme:123", j.ExternalId);
        Assert.Equal("Cairo", j.Location);
        Assert.Equal("Acme", j.CompanyName);
        Assert.NotNull(j.PublishedAt);
    }
}

public class DiscoverySummaryTests
{
    [Theory]
    [InlineData(0, 0, 0, false)]   // nothing configured / nothing found: not a failure
    [InlineData(1, 0, 0, true)]    // failed and nothing came back: retry
    [InlineData(1, 5, 2, false)]   // partial failure: other sources worked, do not retry
    public void AllSourcesFailed_only_when_failures_and_no_results(int failed, int fetched, int stored, bool expected) =>
        Assert.Equal(expected, new DiscoverySummary(1, fetched, stored, failed).AllSourcesFailed);
}
