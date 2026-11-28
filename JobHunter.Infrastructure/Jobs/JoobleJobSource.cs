using System.Net.Http.Json;
using System.Text.Json;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Jobs;

public class JoobleOptions
{
    /// <summary>API key requested at jooble.org/api/about. Keep it in user-secrets.</summary>
    public string ApiKey { get; set; } = "";
    /// <summary>Where to search, as free text, e.g. "Egypt", "Cairo", "United Arab Emirates", "Dubai", "Saudi Arabia".</summary>
    public List<string> Locations { get; set; } = new();
    public int MaxQueriesPerSearch { get; set; } = 3;
    public int CacheMinutes { get; set; } = 60;
    public string BaseUrl { get; set; } = "https://jooble.org/";
}

/// <summary>
/// Jooble's job-search API, which aggregates listings from many sites and covers Egypt, the UAE and other Gulf countries.
/// Results are cached for an hour so the 5-minute discovery cycle stays within the key's quota.
/// </summary>
public class JoobleJobSource(
    HttpClient http, IOptions<JoobleOptions> options, IMemoryCache cache, ILogger<JoobleJobSource> logger) : IJobSource
{
    public const string SourceName = "Jooble";
    private readonly JoobleOptions _o = options.Value;

    public string Name => SourceName;

    private bool IsConfigured => !string.IsNullOrWhiteSpace(_o.ApiKey) && _o.Locations.Count > 0;

    public async Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria criteria, CancellationToken ct = default)
    {
        if (!IsConfigured || !System.Text.RegularExpressions.Regex.IsMatch(_o.ApiKey, "^[A-Za-z0-9-]{8,80}$"))
            return Array.Empty<JobDto>();

        var titles = criteria.Titles.Take(Math.Max(1, _o.MaxQueriesPerSearch)).ToList();
        if (titles.Count == 0) return Array.Empty<JobDto>();

        var result = new List<JobDto>();
        foreach (var location in _o.Locations.Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var title in titles)
        {
            ct.ThrowIfCancellationRequested();
            var key = $"jooble|{location}|{title}".ToLowerInvariant();
            IReadOnlyList<JobDto>? jobs;
            try
            {
                jobs = await cache.GetOrCreateAsync(key, async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(Math.Max(5, _o.CacheMinutes));
                    return await FetchAsync(title, location, ct);
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Jooble query failed ({ErrorType})", ex.GetType().Name);   // never log the URL: it holds the key
                continue;
            }
            if (jobs is not null) result.AddRange(jobs.Where(j => JobFilter.Matches(JobNormalizer.Normalize(j), criteria)));
        }
        return result;
    }

    public Task<JobDto?> GetDetailsAsync(string externalId, CancellationToken ct = default) => Task.FromResult<JobDto?>(null);

    private async Task<IReadOnlyList<JobDto>> FetchAsync(string keywords, string location, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync($"api/{_o.ApiKey}", new { keywords, location, page = "1" }, ct);
        res.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Parse(doc.RootElement);
    }

    public static List<JobDto> Parse(JsonElement root)
    {
        var list = new List<JobDto>();
        if (!root.TryGetProperty("jobs", out var jobs) || jobs.ValueKind != JsonValueKind.Array) return list;

        foreach (var j in jobs.EnumerateArray())
        {
            var title = Str(j, "title");
            var link = Str(j, "link");
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link)) continue;

            var id = j.TryGetProperty("id", out var idEl) && idEl.ValueKind is JsonValueKind.Number or JsonValueKind.String ? idEl.ToString() : null;
            var type = (Str(j, "type") ?? "").ToLowerInvariant();
            list.Add(new JobDto
            {
                Source = SourceName,
                ExternalId = string.IsNullOrWhiteSpace(id) || id == "0" ? null : id,   // no id: content hash is used instead
                Title = JobNormalizer.HtmlToText(title),
                CompanyName = Str(j, "company"),
                Description = Str(j, "snippet"),
                Location = Str(j, "location"),
                JobUrl = link,
                PublishedAt = DateTimeOffset.TryParse(Str(j, "updated"), out var dt) ? dt.UtcDateTime : null,
                EmploymentType = type.Contains("part") ? EmploymentType.PartTime
                    : type.Contains("contract") || type.Contains("temporary") ? EmploymentType.Contract
                    : type.Contains("intern") ? EmploymentType.Internship
                    : type.Contains("full") ? EmploymentType.FullTime : EmploymentType.Unknown
            });
        }
        return list;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
