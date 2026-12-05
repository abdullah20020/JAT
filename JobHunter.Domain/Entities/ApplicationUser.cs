using Microsoft.AspNetCore.Identity;

namespace JobHunter.Domain.Entities;

public class ApplicationUser : IdentityUser
{
    public string? FullName { get; set; }
    /// <summary>Master switch for the background search and matching done on this user's behalf. On by default.</summary>
    public bool SearchEnabled { get; set; } = true;
    public bool AutoApplyEnabled { get; set; }      // off by default: user approval required
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<UserCV> CVs { get; set; } = new List<UserCV>();
    public ICollection<UserJobPreference> JobPreferences { get; set; } = new List<UserJobPreference>();
    public ICollection<JobApplication> Applications { get; set; } = new List<JobApplication>();
}
