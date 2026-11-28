using JobHunter.Application.Applications;
using JobHunter.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class SettingsController(UserManager<ApplicationUser> users, IEmailSender email) : Controller
{
    public async Task<IActionResult> Index()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        ViewBag.EmailConfigured = email.IsConfigured;
        ViewBag.DailyCap = JobApplicationService.MaxAutoSendsPerDay;
        return View(user);
    }

    [HttpPost]
    public async Task<IActionResult> Save(string? fullName, bool autoApplyEnabled, bool confirmAutoApply)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();

        // Turning automatic sending ON needs an explicit confirmation; turning it off never does.
        if (autoApplyEnabled && !user.AutoApplyEnabled && !confirmAutoApply)
        {
            TempData["Error"] = "Tick the confirmation box to enable automatic sending.";
            return RedirectToAction(nameof(Index));
        }

        user.FullName = string.IsNullOrWhiteSpace(fullName) ? null : fullName.Trim()[..Math.Min(200, fullName.Trim().Length)];
        user.AutoApplyEnabled = autoApplyEnabled;
        var result = await users.UpdateAsync(user);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "Settings saved." : "Could not save settings.";
        return RedirectToAction(nameof(Index));
    }
}
