using System.Security.Claims;
using JobHunter.Application.Jobs;
using JobHunter.Domain.Entities;
using JobHunter.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class PreferencesController(PreferenceService prefs) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(CancellationToken ct) => View(await prefs.ListAsync(UserId, ct));

    public IActionResult Create() => View("Edit", new PreferenceViewModel());

    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var p = await prefs.GetAsync(UserId, id, ct);
        return p is null ? NotFound() : View(PreferenceViewModel.From(p));
    }

    [HttpPost]
    public async Task<IActionResult> Save(PreferenceViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View("Edit", model);

        var (ok, error) = await prefs.SaveAsync(UserId, model.ToEntity(), ct);
        if (!ok)
        {
            ModelState.AddModelError("", error ?? "Could not save.");
            return View("Edit", model);
        }
        TempData["Success"] = "Search profile saved.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (await prefs.DeleteAsync(UserId, id, ct)) TempData["Success"] = "Search profile deleted.";
        else TempData["Error"] = "Search profile not found.";
        return RedirectToAction(nameof(Index));
    }
}
