using System.Text.Json;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Jobs;
using JobHunter.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JobHunter.Tests;

public class LinkedInAlertParserTests
{
    // Synthetic email shaped like a LinkedIn alert: image link + title link + "view job" button per card.
    private const string Email = """
        <html><body>
        <table><tr><td>
          <a href="https://www.linkedin.com/comm/jobs/view/3912345678?trackingId=abc&amp;refId=xyz"><img src="x.png"></a>
          <a href="https://www.linkedin.com/comm/jobs/view/3912345678?trackingId=abc&amp;refId=xyz">Senior .NET Developer</a>
          <p>Acme Corp</p>
          <p>Cairo, Egypt</p>
          <p>Easy Apply</p>
          <a href="https://www.linkedin.com/comm/jobs/view/3912345678?trackingId=abc">View job</a>
        </td></tr>
        <tr><td>
          <a href="https://www.linkedin.com/jobs/view/senior-backend-engineer-at-beta-3999999999?x=1">Backend Engineer</a>
          <p>Beta Ltd · Remote</p>
          <p>5 connections</p>
        </td></tr>
        <tr><td><a href="https://www.linkedin.com/jobs/search/?keywords=dotnet">See all jobs</a></td></tr>
        <tr><td><a href="https://evil.example.com/jobs/view/1234567890">Fake Job</a></td></tr>
        </table></body></html>
        """;

    [Fact]
    public void Extracts_each_job_once_with_clean_link()
    {
        var jobs = LinkedInAlertParser.Parse(Email);
        Assert.Equal(2, jobs.Count);

        var a = jobs.Single(j => j.ExternalId == "li:3912345678");
        Assert.Equal("Senior .NET Developer", a.Title);
        Assert.Equal("Acme Corp", a.CompanyName);
        Assert.Equal("Cairo, Egypt", a.Location);
        Assert.Equal("https://www.linkedin.com/jobs/view/3912345678", a.JobUrl);   // tracking params removed
        Assert.Equal("LinkedIn", a.Source);
    }

    [Fact]
    public void Splits_company_and_location_on_one_line()
    {
        var b = LinkedInAlertParser.Parse(Email).Single(j => j.ExternalId == "li:3999999999");
        Assert.Equal("Backend Engineer", b.Title);
        Assert.Equal("Beta Ltd", b.CompanyName);
        Assert.Equal("Remote", b.Location);
    }

    [Fact]
    public void Ignores_non_linkedin_links_and_buttons()
    {
        var jobs = LinkedInAlertParser.Parse(Email);
        Assert.DoesNotContain(jobs, j => j.Title == "Fake Job");
        Assert.DoesNotContain(jobs, j => j.Title.StartsWith("See all", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(jobs, j => j.Title == "View job");
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body>no links</body></html>")]
    public void Empty_or_linkless_email_gives_no_jobs(string html) => Assert.Empty(LinkedInAlertParser.Parse(html));
}

public class AdzunaParseTests
{
    [Fact]
    public void Parses_results()
    {
        const string json = """
            {"results":[{"id":"4455","title":"Senior <strong>Python</strong> Developer","company":{"display_name":"Acme"},
            "location":{"display_name":"London, UK"},"description":"Great role...","redirect_url":"https://www.adzuna.co.uk/land/ad/4455",
            "created":"2026-11-20T10:00:00Z","contract_time":"full_time"},{"title":"no id"}]}
            """;
        var jobs = AdzunaJobSource.Parse(JsonDocument.Parse(json).RootElement);
        var j = Assert.Single(jobs);
        Assert.Equal("4455", j.ExternalId);
        Assert.Equal("Senior Python Developer", j.Title);
        Assert.Equal("Acme", j.CompanyName);
        Assert.Equal(EmploymentType.FullTime, j.EmploymentType);
        Assert.NotNull(j.PublishedAt);
    }

    [Fact]
    public async Task Unconfigured_source_returns_nothing_without_calling_the_api()
    {
        var src = new AdzunaJobSource(new HttpClient(new ThrowingHandler()),
            Microsoft.Extensions.Options.Options.Create(new AdzunaOptions()),
            new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()),
            NullLogger<AdzunaJobSource>.Instance);
        var r = await src.SearchAsync(new JobSearchCriteria(new[] { "dev" }, new string[0], new string[0], null, WorkMode.Any));
        Assert.Empty(r);
    }

    private class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) =>
            throw new InvalidOperationException("must not be called");
    }
}

public class ManualJobTests
{
    private static (AppDbContext Db, ManualJobService Svc) Make()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return (db, new ManualJobService(db, new JobIngestionService(db, NullLogger<JobIngestionService>.Instance)));
    }

    [Theory]
    [InlineData("https://www.linkedin.com/jobs/view/3912345678/?trackingId=1", "3912345678")]
    [InlineData("https://eg.linkedin.com/jobs/view/senior-dev-at-acme-3912345678?refId=2", "3912345678")]
    [InlineData("https://example.com/jobs/view/3912345678", null)]
    [InlineData(null, null)]
    public void Extracts_linkedin_job_id(string? url, string? expected) => Assert.Equal(expected, ManualJobService.LinkedInId(url));

    [Fact]
    public async Task Linkedin_link_creates_linkedin_job_and_is_deduplicated()
    {
        var (db, svc) = Make();
        var input = new ManualJobInput("Backend Dev", "Acme", "Cairo", "https://www.linkedin.com/jobs/view/3912345678/?trackingId=zz", "Great role");
        var first = await svc.AddAsync("u1", input);
        var second = await svc.AddAsync("u1", input);

        Assert.True(first.Ok);
        Assert.False(first.AlreadyExisted);
        Assert.True(second.AlreadyExisted);
        Assert.Equal(first.JobId, second.JobId);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal("LinkedIn", job.Source);
        Assert.Equal("li:3912345678", job.ExternalId);
        Assert.Equal("https://www.linkedin.com/jobs/view/3912345678", job.JobUrl);
    }

    [Fact]
    public async Task Job_without_link_uses_content_hash_for_dedup()
    {
        var (db, svc) = Make();
        var a = await svc.AddAsync("u1", new ManualJobInput("QA Engineer", "Acme", "Cairo", null, null));
        var b = await svc.AddAsync("u1", new ManualJobInput("qa engineer", "ACME", "Cairo", null, null));
        Assert.Equal(a.JobId, b.JobId);
        Assert.True(b.AlreadyExisted);
        Assert.Equal("Manual", (await db.Jobs.SingleAsync()).Source);
    }

    [Theory]
    [InlineData("", "https://x.test")]
    [InlineData("Title", "javascript:alert(1)")]
    [InlineData("Title", "not a url")]
    public async Task Rejects_bad_input(string title, string url)
    {
        var (_, svc) = Make();
        Assert.False((await svc.AddAsync("u1", new ManualJobInput(title, null, null, url, null))).Ok);
    }
}
