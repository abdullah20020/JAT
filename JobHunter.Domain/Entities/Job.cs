using JobHunter.Domain.Enums;

namespace JobHunter.Domain.Entities;

public class Job
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public string Source { get; set; } = default!;
    public string Title { get; set; } = default!;
    public string? CompanyName { get; set; }
    public string? Description { get; set; }
    public string? Location { get; set; }
    public EmploymentType EmploymentType { get; set; }
    public WorkMode WorkMode { get; set; }
    public string? JobUrl { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime DiscoveredAt { get; set; } = DateTime.UtcNow;
    /// <summary>The last time a source still listed this job.</summary>
    public DateTime? LastSeenAt { get; set; }
    /// <summary>SHA-256 over normalized title+company+location; dedup fallback when ExternalId is missing.</summary>
    public string ContentHash { get; set; } = default!;
}
