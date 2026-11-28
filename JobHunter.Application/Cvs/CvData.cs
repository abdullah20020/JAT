namespace JobHunter.Application.Cvs;

public class CvData
{
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public List<string> Skills { get; set; } = new();
    public List<string> TechnicalSkills { get; set; } = new();
    public decimal TotalExperienceYears { get; set; }
    public List<CvPosition> PreviousPositions { get; set; } = new();
    public List<string> Education { get; set; } = new();
    public List<string> Certifications { get; set; } = new();
    public List<string> PreferredJobTitles { get; set; } = new();
    public string? Location { get; set; }
}

public class CvPosition
{
    public string? Title { get; set; }
    public string? Company { get; set; }
    public string? Period { get; set; }
}
