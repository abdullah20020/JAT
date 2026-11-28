namespace JobHunter.Domain.Entities;

/// <summary>A job that came to a specific user (their alert email or a job they added), so it is scored for them.</summary>
public class UserJobLead
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public int JobId { get; set; }
    public string Origin { get; set; } = default!;   // "LinkedInAlert" or "Manual"
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = default!;
    public Job Job { get; set; } = default!;
}
