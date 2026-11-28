namespace JobHunter.Domain.Entities;

public class ApplicationLog
{
    public int Id { get; set; }
    public int JobApplicationId { get; set; }
    public string Action { get; set; } = default!;
    public string? Details { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public JobApplication JobApplication { get; set; } = default!;
}
