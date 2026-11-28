using System.ComponentModel.DataAnnotations;
using JobHunter.Domain.Entities;
using JobHunter.Domain.Enums;

namespace JobHunter.Web.Models;

public class PreferenceViewModel
{
    public int Id { get; set; }

    [Required, StringLength(200), Display(Name = "Target job titles (comma separated)")]
    public string JobTitle { get; set; } = "";

    [StringLength(1000), Display(Name = "Keywords / required skills (any of, comma separated)")]
    public string? Keywords { get; set; }

    [StringLength(1000), Display(Name = "Excluded keywords")]
    public string? ExcludedKeywords { get; set; }

    [StringLength(200), Display(Name = "Preferred countries / cities (comma separated)")]
    public string? PreferredLocation { get; set; }

    [Display(Name = "Work mode")]
    public WorkMode WorkMode { get; set; }

    [Range(0, 60), Display(Name = "Minimum experience (years)")]
    public decimal MinimumExperience { get; set; }

    [Range(0, 100), Display(Name = "Minimum matching score")]
    public int MinimumMatchScore { get; set; } = 80;

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    public static PreferenceViewModel From(UserJobPreference p) => new()
    {
        Id = p.Id, JobTitle = p.JobTitle, Keywords = p.Keywords, ExcludedKeywords = p.ExcludedKeywords,
        PreferredLocation = p.PreferredLocation, WorkMode = p.WorkMode, MinimumExperience = p.MinimumExperience,
        MinimumMatchScore = p.MinimumMatchScore, IsActive = p.IsActive
    };

    public UserJobPreference ToEntity() => new()
    {
        Id = Id, JobTitle = JobTitle.Trim(), Keywords = Keywords?.Trim(), ExcludedKeywords = ExcludedKeywords?.Trim(),
        PreferredLocation = PreferredLocation?.Trim(), WorkMode = WorkMode, MinimumExperience = MinimumExperience,
        MinimumMatchScore = MinimumMatchScore, IsActive = IsActive
    };
}
