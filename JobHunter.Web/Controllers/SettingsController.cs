using JobHunter.Application.Applications;
using JobHunter.Application.Mailboxes;
using JobHunter.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class SettingsController(UserManager<ApplicationUser> users, IEmailSender email, MailboxService mailboxes) : Controller
{
    public async Task<IActionResult> Index()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        ViewBag.EmailConfigured = email.IsConfigured;
        ViewBag.DailyCap = JobApplicationService.MaxAutoSendsPerDay;
        ViewBag.Mailbox = await mailboxes.GetAsync(user.Id);
        ViewBag.SearchEnabled = user.SearchEnabled;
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

    /// <summary>Pauses or resumes background searching, alert-mailbox reading and matching for this user.</summary>
    [HttpPost]
    public async Task<IActionResult> SetSearch(bool enabled, string? returnUrl)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        user.SearchEnabled = enabled;
        var result = await users.UpdateAsync(user);
        TempData[result.Succeeded ? "Success" : "Error"] = !result.Succeeded ? "Could not change the setting."
            : enabled ? "Automated searches are on." : "Automated searches are paused. Nothing new will be searched, read or matched for you until you resume.";
        return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> SaveMailbox(string? provider, string? username, string? appPassword, bool enabled)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        var (ok, error) = await mailboxes.SaveAsync(user.Id, provider, username, appPassword, enabled);
        TempData[ok ? "Success" : "Error"] = ok
            ? "LinkedIn alerts mailbox saved. It is checked in the background within about 20 minutes."
            : error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> RemoveMailbox()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        TempData["Success"] = await mailboxes.RemoveAsync(user.Id) ? "Mailbox disconnected and the saved password deleted." : "No mailbox was connected.";
        return RedirectToAction(nameof(Index));
    }
}
