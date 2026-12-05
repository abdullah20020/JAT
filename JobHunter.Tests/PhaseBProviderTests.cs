using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using JobHunter.Application.Cvs;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using JobHunter.Infrastructure;
using JobHunter.Infrastructure.Ai;
using JobHunter.Infrastructure.Http;
using JobHunter.Infrastructure.Jobs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace JobHunter.Tests;

/// <summary>Records every request and answers from a queue of canned responses.</summary>
internal class FakeHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses) : HttpMessageHandler
{
    private int _i;
    public List<(HttpRequestMessage Request, string Body)> Calls { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Calls.Add((request, body));
        var make = responses[Math.Min(_i++, responses.Length - 1)];
        return make(request);
    }

    public static Func<HttpRequestMessage, HttpResponseMessage> Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        _ => new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    public static Func<HttpRequestMessage, HttpResponseMessage> Status(HttpStatusCode code) => _ => new HttpResponseMessage(code);
}

// ============================================================ Gemini

public class GeminiTests
{
    private static GeminiLlmClient Client(FakeHandler h, string key = "secret-key-123", string model = "gemini-test-model") =>
        new(new HttpClient(h) { BaseAddress = new Uri("https://example.test/") },
            Options.Create(new GeminiOptions { ApiKey = key, Model = model }));

    private const string Ok = """{"candidates":[{"content":{"parts":[{"text":"{\"a\":"},{"text":"1}"}]},"finishReason":"STOP"}]}""";

    [Fact]
    public async Task Sends_key_in_a_header_never_in_the_url_and_asks_for_json()
    {
        var h = new FakeHandler(FakeHandler.Json(Ok));
        var text = await Client(h).CompleteAsync("system rules", "user text");

        var (req, body) = h.Calls.Single();
        Assert.Equal("{\"a\":1}", text);                                        // text parts are joined
        Assert.Equal("secret-key-123", req.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("secret-key-123", req.RequestUri!.ToString());
        Assert.EndsWith("v1beta/models/gemini-test-model:generateContent", req.RequestUri!.AbsolutePath);

        using var doc = JsonDocument.Parse(body);
        Assert.Equal("application/json", doc.RootElement.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
        Assert.Equal("system rules", doc.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal("user text", doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("", "gemini-x")]
    [InlineData("key", "")]                      // model is deliberately empty by default
    [InlineData("key", "../../etc")]             // would escape the URL path
    [InlineData("key", "a b")]
    public void Not_configured_without_key_or_a_safe_model_name(string key, string model) =>
        Assert.False(Client(new FakeHandler(), key, model).IsConfigured);

    [Fact]
    public async Task Unconfigured_client_does_not_call_the_api()
    {
        var h = new FakeHandler(FakeHandler.Json(Ok));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Client(h, model: "").CompleteAsync("s", "u"));
        Assert.Empty(h.Calls);
    }

    [Theory]
    [InlineData("""{"promptFeedback":{"blockReason":"SAFETY"}}""")]
    [InlineData("""{"candidates":[]}""")]
    [InlineData("""{"candidates":[{"content":{"parts":[{"text":""}]}}]}""")]
    [InlineData("""{}""")]
    public async Task Blocked_or_empty_answers_are_errors(string json) =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => Client(new FakeHandler(FakeHandler.Json(json))).CompleteAsync("s", "u"));

    [Fact]
    public async Task Error_status_becomes_a_safe_message_without_the_key()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Client(new FakeHandler(FakeHandler.Status(HttpStatusCode.Forbidden))).CompleteAsync("s", "u"));
        Assert.Contains("403", ex.Message);
        Assert.DoesNotContain("secret-key-123", ex.Message);
    }

    // ---------------- provider switch through the real DI registration ----------------

    private static ILlmClient Resolve(string? provider)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Server=x;Database=x",
            ["BackgroundJobs:Enabled"] = "false",
            ["Storage:KeysRoot"] = Path.Combine(Path.GetTempPath(), "jh-test-keys")
        };
        if (provider is not null) settings["Llm:Provider"] = provider;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(config, Path.GetTempPath());
        return services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<ILlmClient>();
    }

    [Fact] public void Default_provider_is_anthropic() => Assert.IsType<AnthropicLlmClient>(Resolve(null));
    [Fact] public void Provider_can_be_switched_to_gemini() => Assert.IsType<GeminiLlmClient>(Resolve("Gemini"));
    [Fact] public void Provider_name_is_case_insensitive() => Assert.IsType<GeminiLlmClient>(Resolve("gEmInI"));
    [Fact] public void Unknown_provider_falls_back_to_anthropic() => Assert.IsType<AnthropicLlmClient>(Resolve("whatever"));
}

// ============================================================ resilience

public class ResilienceTests
{
    private static HttpClient ClientWith(FakeHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("t")
            .AddProviderResilience(new ProviderPolicy(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), 2, TimeSpan.FromMilliseconds(1)))
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("t");
    }

    [Fact]
    public async Task Transient_server_errors_are_retried_until_success()
    {
        var h = new FakeHandler(FakeHandler.Status(HttpStatusCode.ServiceUnavailable), FakeHandler.Status(HttpStatusCode.BadGateway), FakeHandler.Json("{}"));
        var res = await ClientWith(h).GetAsync("https://example.test/x");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(3, h.Calls.Count);
    }

    [Fact]
    public async Task Rate_limited_responses_are_retried()
    {
        var h = new FakeHandler(FakeHandler.Status(HttpStatusCode.TooManyRequests), FakeHandler.Json("{}"));
        Assert.Equal(HttpStatusCode.OK, (await ClientWith(h).GetAsync("https://example.test/x")).StatusCode);
        Assert.Equal(2, h.Calls.Count);
    }

    [Fact]
    public async Task Client_errors_are_not_retried()
    {
        var h = new FakeHandler(FakeHandler.Status(HttpStatusCode.NotFound), FakeHandler.Json("{}"));
        Assert.Equal(HttpStatusCode.NotFound, (await ClientWith(h).GetAsync("https://example.test/x")).StatusCode);
        Assert.Single(h.Calls);
    }

    [Fact]
    public async Task Gives_up_after_the_configured_number_of_retries()
    {
        var h = new FakeHandler(FakeHandler.Status(HttpStatusCode.ServiceUnavailable));
        var res = await ClientWith(h).GetAsync("https://example.test/x");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal(3, h.Calls.Count);          // first try + 2 retries
    }

    [Fact]
    public async Task Outbound_budget_stops_requests_beyond_the_limit()
    {
        using var limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = 1, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromHours(1), QueueLimit = 0, AutoReplenishment = false
        });
        var inner = new FakeHandler(FakeHandler.Json("{}"));
        var client = new HttpClient(new OutboundRateLimitHandler(limiter) { InnerHandler = inner });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("https://example.test/1")).StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://example.test/2"));
        Assert.Single(inner.Calls);
    }
}

// ============================================================ Tavily

public class TavilyTests
{
    private class FakeLlm(Func<string>? answer = null, bool configured = true) : ILlmClient
    {
        public int Calls;
        public bool IsConfigured => configured;
        public Task<string> CompleteAsync(string s, string u, CancellationToken ct = default)
        {
            Calls++;
            return answer is null ? throw new InvalidOperationException("down") : Task.FromResult(answer());
        }
    }

    private static JobSearchCriteria Crit(string titles = "Backend Developer, C# Developer", string? location = "Egypt",
        WorkMode wm = WorkMode.Remote, string kw = "", string excl = "") =>
        new(JobFilter.SplitList(titles), JobFilter.SplitList(kw), JobFilter.SplitList(excl), location, wm);

    private static (TavilyJobSource Src, FakeHandler Handler, FakeLlm Llm) Make(
        string responseJson, TavilyOptions? opts = null, FakeLlm? llm = null)
    {
        var handler = new FakeHandler(FakeHandler.Json(responseJson));
        llm ??= new FakeLlm(configured: false);
        opts ??= new TavilyOptions { ApiKey = "tvly-secret", IncludeDomains = { "boards.greenhouse.io", "linkedin.com" } };
        var src = new TavilyJobSource(new HttpClient(handler) { BaseAddress = new Uri("https://api.tavily.test/") },
            Options.Create(opts), new MemoryCache(new MemoryCacheOptions()), llm, NullLogger<TavilyJobSource>.Instance);
        return (src, handler, llm);
    }

    private const string Results = """
        {"results":[
          {"title":"Job Application for Senior Backend Developer at Acme","url":"https://boards.greenhouse.io/acme/jobs/4455?gh_src=x","content":"Apply now. Responsibilities include building APIs."},
          {"title":"Backend Engineer | LinkedIn","url":"https://www.linkedin.com/jobs/view/3912345678/?trackingId=1","content":"Delta Systems is hiring."},
          {"title":"1,204 Backend Developer jobs in Egypt","url":"https://www.indeed.com/q-backend-developer-l-egypt-jobs.html","content":"Browse jobs"},
          {"title":"How to become a backend developer","url":"https://blog.example.com/backend","content":"Tips and advice"}
        ]}
        """;

    // ---------------- query and url helpers ----------------

    [Fact]
    public void Builds_the_query_like_the_spec_example() =>
        Assert.Equal(".NET Backend Developer OR C# Developer OR ASP.NET Core Developer jobs in Egypt remote",
            TavilyJobSource.BuildQuery(Crit(".NET Backend Developer, C# Developer, ASP.NET Core Developer, Extra Title")));

    [Fact]
    public void Query_uses_only_first_place_and_a_few_keywords() =>
        Assert.Equal("QA Engineer jobs in Dubai hybrid selenium cypress jest",
            TavilyJobSource.BuildQuery(Crit("QA Engineer", "Dubai, Abu Dhabi", WorkMode.Hybrid, "selenium, cypress, jest, extra")));

    [Fact]
    public void No_titles_means_no_search() => Assert.Null(TavilyJobSource.BuildQuery(Crit("")));

    [Fact]
    public void Query_is_capped()
    {
        var q = TavilyJobSource.BuildQuery(Crit(string.Join(",", Enumerable.Repeat(new string('x', 200), 3))))!;
        Assert.True(q.Length <= 380);
    }

    [Theory]
    [InlineData("https://www.Example.com/Jobs/1/?utm_source=a&ref=b#top", "example.com/Jobs/1")]
    [InlineData("https://indeed.com/viewjob?utm=1&jk=abc123&from=x", "indeed.com/viewjob?jk=abc123")]
    [InlineData("javascript:alert(1)", "")]
    [InlineData("not a url", "")]
    public void Normalizes_urls(string url, string expected) => Assert.Equal(expected, TavilyJobSource.NormalizeUrl(url));

    [Fact]
    public void Same_page_gets_the_same_id_whatever_the_tracking() =>
        Assert.Equal(
            TavilyJobSource.ExternalIdFor("https://www.acme.com/careers/dev-1/?utm_source=a"),
            TavilyJobSource.ExternalIdFor("https://acme.com/careers/dev-1#apply"));

    [Fact]
    public void Different_pages_get_different_ids() =>
        Assert.NotEqual(TavilyJobSource.ExternalIdFor("https://acme.com/careers/dev-1"), TavilyJobSource.ExternalIdFor("https://acme.com/careers/dev-2"));

    // ---------------- classification and title reading ----------------

    [Theory]
    [InlineData("https://boards.greenhouse.io/acme/jobs/4455", "Senior Dev", "x", TavilyJobSource.HitKind.Job)]
    [InlineData("https://www.linkedin.com/jobs/view/3912345678", "Dev", "x", TavilyJobSource.HitKind.Job)]
    [InlineData("https://jobs.lever.co/acme/123e4567-e89b-12d3-a456-426614174000", "Dev", "x", TavilyJobSource.HitKind.Job)]
    [InlineData("https://www.indeed.com/jobs?q=dotnet&l=egypt", "Dotnet jobs", "x", TavilyJobSource.HitKind.NotJob)]
    [InlineData("https://acme.com/careers", "Careers at Acme", "Join us", TavilyJobSource.HitKind.NotJob)]
    [InlineData("https://x.com/blog/how-to-get-a-job", "How to get a job", "tips", TavilyJobSource.HitKind.NotJob)]
    [InlineData("https://bayt.com/en/egypt/jobs/backend-developer-jobs/", "Backend Developer jobs in Egypt", "x", TavilyJobSource.HitKind.NotJob)]
    [InlineData("https://acme.com/careers/senior-dev", "Senior Developer", "Apply today. Requirements: 5 years experience.", TavilyJobSource.HitKind.Unsure)]
    [InlineData("https://acme.com/careers/senior-dev", "Senior Developer", "Our story", TavilyJobSource.HitKind.NotJob)]
    [InlineData("https://acme.com/about", "About us", "Apply requirements experience", TavilyJobSource.HitKind.NotJob)]
    public void Classifies_hits(string url, string title, string content, TavilyJobSource.HitKind expected) =>
        Assert.Equal(expected, TavilyJobSource.Classify(url, title, content));

    [Theory]
    [InlineData("Job Application for Senior Backend Developer at Acme", "Senior Backend Developer", "Acme")]
    [InlineData("Backend Engineer - Delta Systems | LinkedIn", "Backend Engineer", "Delta Systems")]
    [InlineData("Backend Engineer | Wuzzuf", "Backend Engineer", null)]
    [InlineData(".NET Developer", ".NET Developer", null)]
    public void Reads_title_and_company(string raw, string title, string? company)
    {
        var (t, c) = TavilyJobSource.ParseTitle(raw);
        Assert.Equal(title, t);
        Assert.Equal(company, c);
    }

    // ---------------- searching ----------------

    [Fact]
    public async Task Searches_with_a_bearer_header_and_returns_only_real_job_pages()
    {
        var (src, h, _) = Make(Results);
        var jobs = await src.SearchAsync(Crit());

        var (req, body) = h.Calls.Single();
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        Assert.Equal("tvly-secret", req.Headers.Authorization.Parameter);
        Assert.DoesNotContain("tvly-secret", req.RequestUri!.ToString());

        using var doc = JsonDocument.Parse(body);
        Assert.Contains("Backend Developer OR C# Developer jobs in Egypt remote", doc.RootElement.GetProperty("query").GetString());
        Assert.Equal("week", doc.RootElement.GetProperty("time_range").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("include_domains").GetArrayLength());
        Assert.False(doc.RootElement.TryGetProperty("exclude_domains", out _));      // empty list is omitted

        Assert.Equal(2, jobs.Count);                                                // listing page and blog dropped
        var gh = jobs.Single(j => j.JobUrl!.Contains("greenhouse"));
        Assert.Equal("Tavily", gh.Source);
        Assert.Equal("Senior Backend Developer", gh.Title);
        Assert.Equal("Acme", gh.CompanyName);
        Assert.StartsWith("url:", gh.ExternalId);
        Assert.Equal("https://boards.greenhouse.io/acme/jobs/4455?gh_src=x", gh.JobUrl);   // the original link is kept
    }

    [Fact]
    public async Task Linkedin_hits_keep_only_the_link_and_excerpt()
    {
        var (src, h, _) = Make(Results);
        var li = (await src.SearchAsync(Crit())).Single(j => j.JobUrl!.Contains("linkedin"));
        Assert.Equal("Delta Systems is hiring.", li.Description);           // the excerpt, nothing fetched
        Assert.Single(h.Calls);                                              // no request to linkedin.com
    }

    [Fact]
    public async Task Results_are_cached_so_repeated_cycles_do_not_spend_credits()
    {
        var (src, h, _) = Make(Results);
        await src.SearchAsync(Crit());
        await src.SearchAsync(Crit());
        Assert.Single(h.Calls);
    }

    [Fact]
    public async Task Without_a_key_or_titles_no_request_is_made()
    {
        var (noKey, h1, _) = Make(Results, new TavilyOptions());
        Assert.Empty(await noKey.SearchAsync(Crit()));
        Assert.Empty(h1.Calls);

        var (src, h2, _) = Make(Results);
        Assert.Empty(await src.SearchAsync(Crit(titles: "")));
        Assert.Empty(h2.Calls);
    }

    [Fact]
    public async Task Excluded_keywords_still_apply()
    {
        var (src, _, _) = Make(Results);
        var jobs = await src.SearchAsync(Crit(excl: "Responsibilities"));
        Assert.DoesNotContain(jobs, j => j.JobUrl!.Contains("greenhouse"));
        Assert.Single(jobs);
    }

    [Fact]
    public async Task Provider_failure_returns_nothing_instead_of_throwing()
    {
        var handler = new FakeHandler(FakeHandler.Status(HttpStatusCode.InternalServerError));
        var src = new TavilyJobSource(new HttpClient(handler) { BaseAddress = new Uri("https://api.tavily.test/") },
            Options.Create(new TavilyOptions { ApiKey = "k" }), new MemoryCache(new MemoryCacheOptions()),
            new FakeLlm(configured: false), NullLogger<TavilyJobSource>.Instance);
        Assert.Empty(await src.SearchAsync(Crit()));
    }

    // ---------------- optional AI extraction ----------------

    private const string UnsureResults = """
        {"results":[{"title":"Senior Developer","url":"https://acme.com/careers/senior-dev","content":"Apply today. Requirements: 5 years experience."}]}
        """;

    private static TavilyOptions AiOn() => new() { ApiKey = "k", UseAiExtraction = true };

    [Fact]
    public async Task Ai_reads_unclear_results_when_enabled()
    {
        var llm = new FakeLlm(() => """{"isJob":true,"title":"Senior .NET Developer","company":"Acme Ltd","location":"Cairo, Egypt"}""");
        var (src, _, _) = Make(UnsureResults, AiOn(), llm);
        var job = Assert.Single(await src.SearchAsync(Crit()));
        Assert.Equal("Senior .NET Developer", job.Title);
        Assert.Equal("Acme Ltd", job.CompanyName);
        Assert.Equal("Cairo, Egypt", job.Location);
    }

    [Fact]
    public async Task Ai_can_reject_a_result_that_is_not_a_single_job()
    {
        var llm = new FakeLlm(() => """{"isJob":false,"title":null,"company":null,"location":null}""");
        var (src, _, _) = Make(UnsureResults, AiOn(), llm);
        Assert.Empty(await src.SearchAsync(Crit()));
    }

    [Fact]
    public async Task Ai_failure_falls_back_to_the_title_as_it_is()
    {
        var (src, _, llm) = Make(UnsureResults, AiOn(), new FakeLlm(answer: null));
        var job = Assert.Single(await src.SearchAsync(Crit()));
        Assert.Equal("Senior Developer", job.Title);
        Assert.Equal(1, llm.Calls);
    }

    [Fact]
    public async Task Ai_is_not_called_unless_enabled_or_configured()
    {
        var llm = new FakeLlm(() => "{}");
        await Make(UnsureResults, new TavilyOptions { ApiKey = "k" }, llm).Src.SearchAsync(Crit());
        Assert.Equal(0, llm.Calls);

        var off = new FakeLlm(() => "{}", configured: false);
        await Make(UnsureResults, AiOn(), off).Src.SearchAsync(Crit());
        Assert.Equal(0, off.Calls);
    }

    [Theory]
    [InlineData("""{"isJob":true,"title":"Visit http://evil.test","company":"A"}""")]
    [InlineData("""{"isJob":true,"title":"","company":"A"}""")]
    [InlineData("not json at all")]
    public void Malformed_or_unsafe_ai_answers_are_rejected(string raw) =>
        Assert.ThrowsAny<Exception>(() => TavilyJobSource.ReadExtraction(raw));

    [Fact]
    public void Unsafe_company_or_location_text_is_dropped_but_the_job_is_kept()
    {
        var r = TavilyJobSource.ReadExtraction("""{"isJob":true,"title":"Dev","company":"mail me@evil.test","location":"https://x.test"}""");
        Assert.Equal(("Dev", null, null), (r!.Value.Title, r.Value.Company, r.Value.Location));
    }
}
