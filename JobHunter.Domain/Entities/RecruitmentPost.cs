namespace JobHunter.Domain.Entities;

public class RecruitmentPost
{
    public int Id { get; set; }
    public string? ExternalId { get; set; }
    public string Source { get; set; } = default!;
    public string Content { get; set; } = default!;
    public string? Author { get; set; }
    public string? CompanyName { get; set; }
    public string? PostUrl { get; set; }
    public DateTime? PublishedAt { get; set; }
    public string? ExtractedJobTitle { get; set; }
}
