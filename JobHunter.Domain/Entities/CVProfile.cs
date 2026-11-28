namespace JobHunter.Domain.Entities;

public class CVProfile
{
    public int Id { get; set; }
    public int UserCVId { get; set; }
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public decimal TotalExperienceYears { get; set; }
    public string ExtractedDataJson { get; set; } = "{}";
    public DateTime ParsedAt { get; set; } = DateTime.UtcNow;

    public UserCV UserCV { get; set; } = default!;
}
