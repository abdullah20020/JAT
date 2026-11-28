namespace JobHunter.Domain.Entities;

public class JobMatchResult
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public int JobId { get; set; }
    public int CVProfileId { get; set; }
    public int MatchScore { get; set; }
    public string MatchingSkillsJson { get; set; } = "[]";
    public string MissingSkillsJson { get; set; } = "[]";
    public string? Explanation { get; set; }
    /// <summary>Criterion scores and compatibility notes (JSON).</summary>
    public string? DetailsJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = default!;
    public Job Job { get; set; } = default!;
    public CVProfile CVProfile { get; set; } = default!;
}
