using System.Security.Claims;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class JobsController(JobQueryService jobs, ManualJobService manual, JobStateService states) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(
        string? search, string? company, string? location, EmploymentType? type, int? days,
        int? minScore, ApplicationStatus? status, JobListState state = JobListState.Active, int page = 1,
        CancellationToken ct = default)
    {
        DateTime? since = days is > 0 ? DateTime.UtcNow.AddDays(-days.Value) : null;
        var result = await jobs.ListForUserAsync(UserId,
            new UserJobFilter(minScore, status, company, location, type, since, search, page, State: state), ct);
        ViewBag.Search = search; ViewBag.Company = company; ViewBag.Location = location; ViewBag.Type = type;
        ViewBag.Days = days; ViewBag.MinScore = minScore; ViewBag.Status = status; ViewBag.State = state;
        return View(result);
    }

    public IActionResult Add() => View(new JobHunter.Web.Models.AddJobViewModel());

    [HttpPost]
    public async Task<IActionResult> Add(JobHunter.Web.Models.AddJobViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);
        var r = await manual.AddAsync(UserId, new ManualJobInput(model.Title, model.Company, model.Location, model.Url, model.Description), ct);
        if (!r.Ok)
        {
            ModelState.AddModelError("", r.Error ?? "Could not add the job.");
            return View(model);
        }
        TempData[r.AlreadyExisted ? "Warning" : "Success"] = r.AlreadyExisted
            ? "This job was already in the list."
            : "Job added. It will be scored in the next matching run (within about 5 minutes) if it fits one of your active search profiles.";
        return r.JobId is { } id ? RedirectToAction(nameof(Details), new { id }) : RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var item = await jobs.GetForUserAsync(UserId, id, ct);
        return item is null ? NotFound() : View(item);
    }

    // ---- Saved / dismissed. Database only; they act on the signed-in user's own state. ----

    [HttpPost] public Task<IActionResult> Save(int id, string? returnUrl, CancellationToken ct) => Act(id, JobStateAction.Save, "Saved.", returnUrl, ct);
    [HttpPost] public Task<IActionResult> Unsave(int id, string? returnUrl, CancellationToken ct) => Act(id, JobStateAction.Unsave, "Removed from saved.", returnUrl, ct);
    [HttpPost] public Task<IActionResult> Dismiss(int id, string? returnUrl, CancellationToken ct) => Act(id, JobStateAction.Dismiss, "Dismissed. It is hidden from your lists; find it under Dismissed to restore it.", returnUrl, ct);
    [HttpPost] public Task<IActionResult> Restore(int id, string? returnUrl, CancellationToken ct) => Act(id, JobStateAction.Restore, "Restored.", returnUrl, ct);

    private async Task<IActionResult> Act(int id, JobStateAction action, string message, string? returnUrl, CancellationToken ct)
    {
        if (!await states.SetAsync(UserId, id, action, ct)) return NotFound();
        TempData["Success"] = message;
        // Only local addresses: a crafted link cannot send the user to another site.
        return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction(nameof(Details), new { id });
    }
}
