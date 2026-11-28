using System.Text.Json;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Jobs;

public class AdzunaOptions
{
    public string AppId { get; set; } = "";
    public string AppKey { get; set; } = "";   // keep in user-secrets
    /// <summary>Adzuna country codes, e.g. "gb", "us", "de", "in", "ae" is NOT supported. See README.</summary>
    public List<string> Countries { get; set; } = new();
    public int ResultsPerQuery { get; set; } = 50;
    public int MaxQueriesPerSearch { get; set; } = 3;
    public int CacheMinutes { get; set; } = 60;
    public string BaseUrl { get; set; } = "https://api.adzuna.com/";
}

/// <summary>
/// Adzuna's official job search API (free key from developer.adzuna.com). Results are cached for an hour so the
/// 5-minute discovery cycle stays within the free quota.
/// </summary>
public class AdzunaJobSource(
    HttpClient http, IOptions<AdzunaOptions> options, IMemoryCache cache, ILogger<AdzunaJobSource> logger) : IJobSource
{
    public const string SourceName = "Adzuna";
    private readonly AdzunaOptions _o = options.Value;

    public string Name => SourceName;

    private bool IsConfigured => !string.IsNullOrWhiteSpace(_o.AppId) && !string.IsNullOrWhiteSpace(_o.AppKey) && _o.Countries.Count > 0;

    public async Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria criteria, CancellationToken ct = default)
    {
        if (!IsConfigured) return Array.Empty<JobDto>();

        var titles = criteria.Titles.Take(Math.Max(1, _o.MaxQueriesPerSearch)).ToList();
        if (titles.Count == 0) return Array.Empty<JobDto>();

        var result = new List<JobDto>();
        foreach (var country in _o.Countries.Where(c => System.Text.RegularExpressions.Regex.IsMatch(c ?? "", "^[a-zA-Z]{2}$")))
        foreach (var title in titles)
        {
            ct.ThrowIfCancellationRequested();
            var where = FirstPlace(criteria.Location);
            var key = $"adzuna|{country}|{title}|{where}".ToLowerInvariant();
            IReadOnlyList<JobDto>? jobs;
            try
            {
                jobs = await cache.GetOrCreateAsync(key, async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(Math.Max(5, _o.CacheMinutes));
                    return await FetchAsync(country.ToLowerInvariant(), title, where, ct);
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Adzuna query failed ({ErrorType})", ex.GetType().Name); // never log the URL: it holds the key
                continue;
            }
            if (jobs is not null) result.AddRange(jobs.Where(j => JobFilter.Matches(JobNormalizer.Normalize(j), criteria)));
        }
        return result;
    }

    public Task<JobDto?> GetDetailsAsync(string externalId, CancellationToken ct = default) =>
        Task.FromResult<JobDto?>(null); // search results already carry what the API offers

    private async Task<IReadOnlyList<JobDto>> FetchAsync(string country, string what, string? where, CancellationToken ct)
    {
        var url = $"v1/api/jobs/{country}/search/1?app_id={Uri.EscapeDataString(_o.AppId)}&app_key={Uri.EscapeDataString(_o.AppKey)}" +
                  $"&results_per_page={Math.Clamp(_o.ResultsPerQuery, 1, 50)}&sort_by=date&what={Uri.EscapeDataString(what)}" +
                  (where is null ? "" : $"&where={Uri.EscapeDataString(where)}");
        using var res = await http.GetAsync(url, ct);
        res.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return Parse(doc.RootElement);
    }

    public static List<JobDto> Parse(JsonElement root)
    {
        var list = new List<JobDto>();
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return list;

        foreach (var r in results.EnumerateArray())
        {
            var id = r.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
            var title = Str(r, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

            DateTime? created = DateTimeOffset.TryParse(Str(r, "created"), out var dt) ? dt.UtcDateTime : null;
            var contractTime = Str(r, "contract_time");
            var contractType = Str(r, "contract_type");
            list.Add(new JobDto
            {
                Source = SourceName,
                ExternalId = id,
                Title = title,   // Adzuna wraps matches in <strong>; the normalizer strips tags below
                CompanyName = Nested(r, "company", "display_name"),
                Description = Str(r, "description"),
                Location = Nested(r, "location", "display_name"),
                JobUrl = Str(r, "redirect_url"),
                PublishedAt = created,
                EmploymentType = contractType == "contract" ? EmploymentType.Contract
                    : contractTime == "part_time" ? EmploymentType.PartTime
                    : contractTime == "full_time" ? EmploymentType.FullTime : EmploymentType.Unknown
            } with { Title = JobNormalizer.HtmlToText(title) });
        }
        return list;
    }

    private static string? FirstPlace(string? location) =>
        location?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Nested(JsonElement e, string obj, string name) =>
        e.TryGetProperty(obj, out var o) ? Str(o, name) : null;
}
