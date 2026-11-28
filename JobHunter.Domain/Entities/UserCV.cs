namespace JobHunter.Domain.Entities;

public class UserCV
{
    public int Id { get; set; }
    public string UserId { get; set; } = default!;
    public string FileName { get; set; } = default!;
    public string FilePath { get; set; } = default!;
    public string FileType { get; set; } = default!;
    public bool IsActive { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser User { get; set; } = default!;
    public CVProfile? Profile { get; set; }
}
