using System.Security.Claims;
using JobHunter.Application.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.ViewComponents;

/// <summary>The unread-notification counter in the top bar.</summary>
public class NotificationBellViewComponent(NotificationService notifications) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var id = (User as ClaimsPrincipal)?.FindFirstValue(ClaimTypes.NameIdentifier);
        return View(id is null ? 0 : await notifications.UnreadCountAsync(id));
    }
}
