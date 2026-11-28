using JobHunter.Domain.Enums;

namespace JobHunter.Domain.Entities;

public class UserJobPreference
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public string JobTitle { get; set; } = default!;
    public string? Keywords { get; set; }
    public string? ExcludedKeywords { get; set; }
    public string? PreferredLocation { get; set; }
    public WorkMode WorkMode { get; set; }
    public decimal MinimumExperience { get; set; }
    public int MinimumMatchScore { get; set; } = 80;
    public bool IsActive { get; set; } = true;

    public ApplicationUser User { get; set; } = default!;
}
