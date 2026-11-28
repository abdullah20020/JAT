using System.Text.Json;
using JobHunter.Application.Jobs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobHunter.Infrastructure.Jobs;

public class GreenhouseOptions
{
    /// <summary>Board tokens of companies that publish jobs on Greenhouse (the part after boards.greenhouse.io/).</summary>
    public List<string> Boards { get; set; } = new();
    public string BaseUrl { get; set; } = "https://boards-api.greenhouse.io/";
}

/// <summary>
/// Reads Greenhouse's public Job Board API (documented, no credentials). Boards are fetched once per
/// few minutes and filtered locally, so several search profiles do not multiply requests.
/// </summary>
public class GreenhouseJobSource(
    HttpClient http, IOptions<GreenhouseOptions> options, IMemoryCache cache, ILogger<GreenhouseJobSource> logger) : IJobSource
{
    public const string SourceName = "Greenhouse";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(4);
    private readonly GreenhouseOptions _o = options.Value;

    public string Name => SourceName;

    public async Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria criteria, CancellationToken ct = default)
    {
        var result = new List<JobDto>();
        foreach (var board in _o.Boards.Where(b => !string.IsNullOrWhiteSpace(b)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<JobDto> jobs;
            try { jobs = await GetBoardAsync(board.Trim(), ct); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                // One unavailable board must not hide the others.
                logger.LogWarning("Greenhouse board {Board} unavailable ({ErrorType})", board, ex.GetType().Name);
                continue;
            }
            result.AddRange(jobs.Where(j => JobFilter.Matches(JobNormalizer.Normalize(j), criteria)));
        }
        return result;
    }

    public async Task<JobDto?> GetDetailsAsync(string externalId, CancellationToken ct = default)
    {
        // External ids are "<board>:<jobId>".
        var parts = externalId.Split(':', 2);
        if (parts.Length != 2) return null;
        var jobs = await GetBoardAsync(parts[0], ct);
        return jobs.FirstOrDefault(j => j.ExternalId == externalId);
    }

    private async Task<IReadOnlyList<JobDto>> GetBoardAsync(string board, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(board, "^[A-Za-z0-9_-]{1,100}$"))
            return Array.Empty<JobDto>();

        var cached = await cache.GetOrCreateAsync("gh:" + board.ToLowerInvariant(), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            using var res = await http.GetAsync($"v1/boards/{Uri.EscapeDataString(board)}/jobs?content=true", ct);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return (IReadOnlyList<JobDto>)Array.Empty<JobDto>();
            res.EnsureSuccessStatusCode();
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return (IReadOnlyList<JobDto>)Parse(board, doc.RootElement);
        });
        return cached ?? Array.Empty<JobDto>();
    }

    public static List<JobDto> Parse(string board, JsonElement root)
    {
        var list = new List<JobDto>();
        if (!root.TryGetProperty("jobs", out var jobs) || jobs.ValueKind != JsonValueKind.Array) return list;

        foreach (var j in jobs.EnumerateArray())
        {
            var id = j.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
            var title = Str(j, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

            DateTime? published = null;
            foreach (var prop in new[] { "first_published", "updated_at" })
                if (DateTimeOffset.TryParse(Str(j, prop), out var dt)) { published = dt.UtcDateTime; break; }

            list.Add(new JobDto
            {
                Source = SourceName,
                ExternalId = $"{board}:{id}",
                Title = title,
                CompanyName = Str(j, "company_name") ?? board,
                Description = Str(j, "content"),
                Location = j.TryGetProperty("location", out var loc) ? Str(loc, "name") : null,
                JobUrl = Str(j, "absolute_url"),
                PublishedAt = published
            });
        }
        return list;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
