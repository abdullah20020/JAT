using System.Text.Json;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure.Jobs;
using Xunit;

namespace JobHunter.Tests;

/// <summary>
/// The emails below are synthetic: they imitate the link shapes of each site's alert emails, not real messages.
/// </summary>
public class MultiSiteAlertParserTests
{
    private const string Mixed = """
        <html><body><table>
        <tr><td>
          <a href="https://ae.indeed.com/rc/clk?jk=0123456789abcdef&amp;fccid=zz&amp;vjs=3">Senior Backend Developer</a>
          <p>Gulf Tech LLC - Dubai, United Arab Emirates</p>
        </td></tr>
        <tr><td>
          <a href="https://www.bayt.com/en/egypt/jobs/software-engineer-4829371/?utm_source=alert">Software Engineer</a>
          <p>Delta Systems</p><p>Cairo, Egypt</p>
        </td></tr>
        <tr><td>
          <a href="https://wuzzuf.net/jobs/p/AbC123xYz-Backend-Engineer-Misr-Co-Cairo-Egypt?utm=1">Backend Engineer</a>
          <p>Misr Co · Cairo, Egypt</p>
        </td></tr>
        <tr><td>
          <a href="https://www.linkedin.com/comm/jobs/view/3912345678?trackingId=a">.NET Developer</a>
          <p>Acme Corp</p><p>Riyadh, Saudi Arabia</p>
        </td></tr>
        <tr><td><a href="https://www.indeed.com/jobs?q=dotnet">See more jobs</a></td></tr>
        <tr><td><a href="https://phishing.example.com/jobs/p/Fake123">Fake</a></td></tr>
        </table></body></html>
        """;

    [Fact]
    public void Reads_jobs_from_all_four_sites()
    {
        var jobs = JobAlertParser.Parse(Mixed);
        Assert.Equal(4, jobs.Count);
        Assert.Equal(new[] { "Bayt", "Indeed", "LinkedIn", "Wuzzuf" }, jobs.Select(j => j.Source).OrderBy(s => s));
    }

    [Fact]
    public void Indeed_uses_country_host_and_job_key()
    {
        var j = JobAlertParser.Parse(Mixed).Single(x => x.Source == "Indeed");
        Assert.Equal("in:0123456789abcdef", j.ExternalId);
        Assert.Equal("https://ae.indeed.com/viewjob?jk=0123456789abcdef", j.JobUrl);
        Assert.Equal("Senior Backend Developer", j.Title);
        Assert.Equal("Gulf Tech LLC", j.CompanyName);
        Assert.Equal("Dubai, United Arab Emirates", j.Location);
    }

    [Fact]
    public void Bayt_link_is_canonical_without_tracking()
    {
        var j = JobAlertParser.Parse(Mixed).Single(x => x.Source == "Bayt");
        Assert.Equal("by:4829371", j.ExternalId);
        Assert.Equal("https://www.bayt.com/en/egypt/jobs/software-engineer-4829371/", j.JobUrl);
        Assert.Equal("Delta Systems", j.CompanyName);
        Assert.Equal("Cairo, Egypt", j.Location);
    }

    [Fact]
    public void Wuzzuf_link_and_company_location()
    {
        var j = JobAlertParser.Parse(Mixed).Single(x => x.Source == "Wuzzuf");
        Assert.Equal("wz:AbC123xYz", j.ExternalId);
        Assert.StartsWith("https://wuzzuf.net/jobs/p/AbC123xYz", j.JobUrl);
        Assert.DoesNotContain("utm", j.JobUrl);
        Assert.Equal("Misr Co", j.CompanyName);
        Assert.Equal("Cairo, Egypt", j.Location);
    }

    [Fact]
    public void Ignores_search_pages_and_lookalike_domains()
    {
        var jobs = JobAlertParser.Parse(Mixed);
        Assert.DoesNotContain(jobs, j => j.Title == "Fake");
        Assert.DoesNotContain(jobs, j => j.Title.StartsWith("See more"));
    }

    [Fact]
    public void Sender_list_covers_exactly_the_four_sites() =>
        Assert.Equal(new[] { "bayt.com", "indeed.com", "linkedin.com", "wuzzuf.net" }, JobAlertParser.SenderDomains.OrderBy(d => d));
}

public class JoobleParseTests
{
    [Fact]
    public void Parses_results()
    {
        const string json = """
            {"totalCount":2,"jobs":[
              {"title":"Senior <b>.NET</b> Developer","location":"Dubai","snippet":"Build APIs...","salary":"","source":"example.com",
               "type":"Full-time","link":"https://jooble.org/desc/-123","company":"Acme","updated":"2026-11-20T09:00:00.0000000","id":-123456789},
              {"title":"No link"}
            ]}
            """;
        var jobs = JoobleJobSource.Parse(JsonDocument.Parse(json).RootElement);
        var j = Assert.Single(jobs);
        Assert.Equal("Senior .NET Developer", j.Title);
        Assert.Equal("-123456789", j.ExternalId);
        Assert.Equal("Acme", j.CompanyName);
        Assert.Equal(EmploymentType.FullTime, j.EmploymentType);
        Assert.NotNull(j.PublishedAt);
    }

    [Fact]
    public void Missing_or_zero_id_falls_back_to_content_hash()
    {
        const string json = """{"jobs":[{"title":"Dev","link":"https://x.test/1","id":0}]}""";
        Assert.Null(Assert.Single(JoobleJobSource.Parse(JsonDocument.Parse(json).RootElement)).ExternalId);
    }
}
