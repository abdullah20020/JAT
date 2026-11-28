using System.Security.Claims;
using JobHunter.Application.Applications;
using JobHunter.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

/// <summary>Database-only actions. Sending and AI drafting happen in background jobs.</summary>
[Authorize]
public class ApplicationsController(JobApplicationService apps) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(ApplicationStatus? status, CancellationToken ct)
    {
        ViewBag.Status = status;
        return View(await apps.ListAsync(UserId, status, ct));
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var app = await apps.GetAsync(UserId, id, ct);
        return app is null ? NotFound() : View(app);
    }

    [HttpPost]
    public async Task<IActionResult> Save(int id, string? subject, string? body, string? coverLetter, CancellationToken ct)
    {
        var (ok, error) = await apps.SaveDraftAsync(UserId, id, subject, body, coverLetter, ct);
        return Done(id, ok, "Draft saved.", error);
    }

    [HttpPost]
    public async Task<IActionResult> Approve(int id, CancellationToken ct)
    {
        var (ok, error) = await apps.ApproveAsync(UserId, id, ct);
        return Done(id, ok, "Approved. The email will be sent shortly.", error);
    }

    [HttpPost]
    public async Task<IActionResult> Retry(int id, CancellationToken ct)
    {
        var (ok, error) = await apps.RetryAsync(UserId, id, ct);
        return Done(id, ok, "Retry queued.", error);
    }

    [HttpPost]
    public async Task<IActionResult> MarkApplied(int id, CancellationToken ct)
    {
        var (ok, error) = await apps.MarkAppliedAsync(UserId, id, ct);
        return Done(id, ok, "Marked as applied.", error);
    }

    [HttpPost]
    public async Task<IActionResult> SetStatus(int id, ApplicationStatus status, CancellationToken ct)
    {
        var (ok, error) = await apps.UpdateOutcomeAsync(UserId, id, status, ct);
        return Done(id, ok, $"Status set to {status}.", error);
    }

    private IActionResult Done(int id, bool ok, string success, string? error)
    {
        if (ok) TempData["Success"] = success; else TempData["Error"] = error ?? "Action failed.";
        return RedirectToAction(nameof(Details), new { id });
    }
}
