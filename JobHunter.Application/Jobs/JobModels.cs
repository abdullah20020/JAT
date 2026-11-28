using JobHunter.Domain.Enums;

namespace JobHunter.Application.Jobs;

/// <summary>Standardized job shape returned by every source.</summary>
public record JobDto
{
    public required string Source { get; init; }
    public string? ExternalId { get; init; }
    public required string Title { get; init; }
    public string? CompanyName { get; init; }
    public string? Description { get; init; }
    public string? Location { get; init; }
    public EmploymentType EmploymentType { get; init; }
    public WorkMode WorkMode { get; init; }
    public string? JobUrl { get; init; }
    public DateTime? PublishedAt { get; init; }
}

public record JobSearchCriteria(
    IReadOnlyList<string> Titles,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> ExcludedKeywords,
    string? Location,
    WorkMode WorkMode);

/// <summary>An independently replaceable job provider. Implementations must not throw for "no results".</summary>
public interface IJobSource
{
    string Name { get; }
    Task<IReadOnlyList<JobDto>> SearchAsync(JobSearchCriteria criteria, CancellationToken ct = default);
    Task<JobDto?> GetDetailsAsync(string externalId, CancellationToken ct = default);
}
