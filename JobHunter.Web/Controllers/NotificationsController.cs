using System.Security.Claims;
using JobHunter.Application.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class NotificationsController(NotificationService notifications) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(CancellationToken ct) => View(await notifications.ListAsync(UserId, 50, ct));

    /// <summary>Marks the notification read and takes the user to the match it is about.</summary>
    [HttpPost]
    public async Task<IActionResult> Open(int id, CancellationToken ct)
    {
        var n = await notifications.MarkReadAsync(UserId, id, ct);
        if (n is null) return NotFound();
        return n.MatchResultId is { } matchId
            ? RedirectToAction("Details", "Matches", new { id = matchId })
            : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(UserId, ct);
        return RedirectToAction(nameof(Index));
    }
}
