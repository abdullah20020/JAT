namespace JobHunter.Application.Cvs;

/// <summary>
/// What was read from a CV. Everything here is automatically extracted and only partly verified (see
/// <see cref="Verification"/>): it is a convenience for matching, not a statement of verified facts.
/// </summary>
public class CvData
{
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    /// <summary>Other skills: soft skills, methods, domains.</summary>
    public List<string> Skills { get; set; } = new();
    /// <summary>Tools and technologies that are neither languages nor frameworks (databases, cloud, DevOps...).</summary>
    public List<string> TechnicalSkills { get; set; } = new();
    public List<string> ProgrammingLanguages { get; set; } = new();
    public List<string> Frameworks { get; set; } = new();
    public decimal TotalExperienceYears { get; set; }
    public List<CvPosition> PreviousPositions { get; set; } = new();
    public List<string> Education { get; set; } = new();
    public List<string> Certifications { get; set; } = new();
    public List<CvProject> Projects { get; set; } = new();
    public List<string> PreferredJobTitles { get; set; } = new();
    public List<string> PreferredLocations { get; set; } = new();
    /// <summary>Where the candidate lives now.</summary>
    public string? Location { get; set; }
    public CvVerification? Verification { get; set; }

    /// <summary>Every skill-like item, without duplicates. This is the pool matching works from.</summary>
    public List<string> AllSkills() =>
        ProgrammingLanguages.Concat(Frameworks).Concat(TechnicalSkills).Concat(Skills)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Languages, frameworks and tools only (no soft skills). Used when writing about the candidate's stack.</summary>
    public List<string> TechStack() =>
        ProgrammingLanguages.Concat(Frameworks).Concat(TechnicalSkills)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

public class CvPosition
{
    public string? Title { get; set; }
    public string? Company { get; set; }
    public string? Period { get; set; }
}

public class CvProject
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public List<string> Technologies { get; set; } = new();
}

/// <summary>What the checks after extraction found.</summary>
public class CvVerification
{
    /// <summary>Items the AI listed that could not be found in the CV text and were therefore removed.</summary>
    public int DroppedCount { get; set; }
    public List<string> DroppedExamples { get; set; } = new();
    /// <summary>"ai" (the AI's estimate), "dates" (from job date ranges) or "stated" (the CV says it).</summary>
    public string ExperienceSource { get; set; } = "ai";
    public decimal? AiExperienceYears { get; set; }
    /// <summary>"high", "medium" or "low".</summary>
    public string Confidence { get; set; } = "medium";
    public List<string> Notes { get; set; } = new();
}
