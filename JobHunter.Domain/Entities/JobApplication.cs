using JobHunter.Domain.Enums;

namespace JobHunter.Domain.Entities;

public class JobApplication
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public int JobId { get; set; }
    public int? MatchResultId { get; set; }
    public ApplicationStatus Status { get; set; } = ApplicationStatus.Discovered;
    public ApplicationChannel ApplicationChannel { get; set; }
    public string? RecipientEmail { get; set; }
    public string? EmailSubject { get; set; }
    public string? EmailBody { get; set; }
    public string? CoverLetter { get; set; }
    public DateTime? AppliedAt { get; set; }
    public string? FailureReason { get; set; }
    public string? ExternalReference { get; set; }

    public ApplicationUser User { get; set; } = default!;
    public Job Job { get; set; } = default!;
    public JobMatchResult? MatchResult { get; set; }
    public ICollection<ApplicationLog> Logs { get; set; } = new List<ApplicationLog>();
}
