using System.Diagnostics;
using System.Security.Claims;
using JobHunter.Application.Dashboard;
using JobHunter.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

public class HomeController(DashboardService dashboard) : Controller
{
    [Authorize]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(await dashboard.GetAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct));

    [AllowAnonymous]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}
