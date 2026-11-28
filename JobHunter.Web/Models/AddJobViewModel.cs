using System.ComponentModel.DataAnnotations;

namespace JobHunter.Web.Models;

public class AddJobViewModel
{
    [Required, StringLength(300)] public string Title { get; set; } = "";
    [StringLength(200)] public string? Company { get; set; }
    [StringLength(200)] public string? Location { get; set; }
    [StringLength(1000), Display(Name = "Job link (LinkedIn or any official page)")] public string? Url { get; set; }
    [StringLength(20000), Display(Name = "Job description (paste it)")] public string? Description { get; set; }
}
