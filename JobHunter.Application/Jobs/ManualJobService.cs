using System.Text.RegularExpressions;
using JobHunter.Application.Abstractions;
using JobHunter.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace JobHunter.Application.Jobs;

public record ManualJobInput(string Title, string? Company, string? Location, string? Url, string? Description);
public record ManualJobResult(bool Ok, string? Error, int? JobId, bool AlreadyExisted);

/// <summary>
/// Lets a user add a job they found themselves (for example on LinkedIn) by pasting its details.
/// Nothing is fetched from the web: the user supplies the text.
/// </summary>
public partial class ManualJobService(IAppDbContext db, JobIngestionService ingestion)
{
    [GeneratedRegex(@"linkedin\.com/(?:comm/)?jobs/view/(?:[^/?#]*-)?(\d{6,})", RegexOptions.IgnoreCase)]
    private static partial Regex LinkedInJobId();

    public static string? LinkedInId(string? url) =>
        url is null ? null : LinkedInJobId().Match(url) is { Success: true } m ? m.Groups[1].Value : null;

    public async Task<ManualJobResult> AddAsync(string userId, ManualJobInput input, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 300) return new(false, "A title is required (max 300 characters).", null, false);
        if (input.Description is { Length: > JobNormalizer.MaxDescription }) return new(false, "The description is too long.", null, false);
        if (!string.IsNullOrWhiteSpace(input.Url) &&
            !(Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out var u) && (u.Scheme is "http" or "https")))
            return new(false, "The link must start with http:// or https://.", null, false);

        var liId = LinkedInId(input.Url);
        var dto = new JobDto
        {
            Source = liId is not null ? "LinkedIn" : "Manual",
            ExternalId = liId is not null ? $"li:{liId}" : null,
            Title = input.Title,
            CompanyName = input.Company,
            Location = input.Location,
            Description = input.Description,
            // Keep the official link only; tracking parameters are dropped for LinkedIn.
            JobUrl = liId is not null ? $"https://www.linkedin.com/jobs/view/{liId}" : input.Url?.Trim(),
            PublishedAt = DateTime.UtcNow
        };

        var created = await ingestion.IngestAsync(new[] { dto }, ct) > 0;

        var normalized = JobNormalizer.Normalize(dto);
        var hash = JobNormalizer.ContentHash(normalized);
        var id = await db.Jobs.AsNoTracking()
            .Where(j => normalized.ExternalId != null
                ? j.Source == normalized.Source && j.ExternalId == normalized.ExternalId
                : j.ExternalId == null && j.ContentHash == hash)
            .Select(j => (int?)j.Id).FirstOrDefaultAsync(ct);

        // Link it to this user so it is scored for them even if its title does not fit a search profile.
        if (id is { } jobId && !await db.UserJobLeads.AnyAsync(l => l.UserId == userId && l.JobId == jobId, ct))
        {
            db.UserJobLeads.Add(new Domain.Entities.UserJobLead { UserId = userId, JobId = jobId, Origin = "Manual" });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { /* already linked by a concurrent request */ }
        }

        return new(true, null, id, !created);
    }
}
