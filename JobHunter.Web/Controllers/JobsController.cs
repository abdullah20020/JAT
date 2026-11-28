using System.Security.Claims;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class JobsController(JobQueryService jobs, ManualJobService manual) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(
        string? search, string? company, string? location, EmploymentType? type, int? days,
        int? minScore, ApplicationStatus? status, int page = 1, CancellationToken ct = default)
    {
        DateTime? since = days is > 0 ? DateTime.UtcNow.AddDays(-days.Value) : null;
        var result = await jobs.ListForUserAsync(UserId,
            new UserJobFilter(minScore, status, company, location, type, since, search, page), ct);
        ViewBag.Search = search; ViewBag.Company = company; ViewBag.Location = location; ViewBag.Type = type;
        ViewBag.Days = days; ViewBag.MinScore = minScore; ViewBag.Status = status;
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
}
