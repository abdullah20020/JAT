using System.Security.Claims;
using JobHunter.Application.Cvs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class CvController(CvService cvs) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(CancellationToken ct) => View(await cvs.ListAsync(UserId, ct));

    [HttpPost]
    [RequestSizeLimit(CvUploadRules.MaxBytes + 100_000)]
    public async Task<IActionResult> Upload(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            TempData["Error"] = "Choose a file to upload.";
            return RedirectToAction(nameof(Index));
        }

        await using var stream = file.OpenReadStream();
        var result = await cvs.UploadAsync(UserId, file.FileName, file.ContentType, stream, ct);
        if (!result.Success)
        {
            TempData["Error"] = result.Error;
            return RedirectToAction(nameof(Index));
        }

        if (result.Warning is not null) TempData["Warning"] = "CV uploaded, but analysis failed: " + result.Warning;
        else TempData["Success"] = "CV uploaded and analyzed.";
        return RedirectToAction(nameof(Details), new { id = result.CvId });
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var cv = await cvs.GetAsync(UserId, id, ct);
        if (cv is null) return NotFound();
        ViewBag.Data = CvService.ReadData(cv.Profile);
        return View(cv);
    }

    public async Task<IActionResult> Download(int id, CancellationToken ct)
    {
        var file = await cvs.OpenAsync(UserId, id, ct);
        if (file is null) return NotFound();
        return File(file.Value.Stream, file.Value.ContentType, file.Value.FileName);
    }

    [HttpPost]
    public async Task<IActionResult> Activate(int id, CancellationToken ct)
    {
        if (!await cvs.ActivateAsync(UserId, id, ct)) return NotFound();
        TempData["Success"] = "Active CV updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Reparse(int id, CancellationToken ct)
    {
        var warning = await cvs.ReparseAsync(UserId, id, ct);
        if (warning is null) TempData["Success"] = "CV analyzed.";
        else TempData["Warning"] = "Analysis failed: " + warning;
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (await cvs.DeleteAsync(UserId, id, ct)) TempData["Success"] = "CV deleted.";
        else TempData["Error"] = "This CV could not be deleted (not found, or already used by match results).";
        return RedirectToAction(nameof(Index));
    }
}
