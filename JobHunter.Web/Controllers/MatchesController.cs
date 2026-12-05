using System.Security.Claims;
using JobHunter.Application.Jobs;
using JobHunter.Application.Matching;
using JobHunter.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace JobHunter.Web.Controllers;

[Authorize]
public class MatchesController(MatchQueryService matches) : Controller
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(
        int? minScore, string? company, string? location, EmploymentType? type, int? days,
        JobListState state = JobListState.Active, int page = 1, CancellationToken ct = default)
    {
        DateTime? since = days is > 0 ? DateTime.UtcNow.AddDays(-days.Value) : null;
        var result = await matches.ListAsync(UserId, new MatchListFilter(minScore, company, location, type, since, page, State: state), ct);
        ViewBag.MinScore = minScore; ViewBag.Company = company; ViewBag.Location = location; ViewBag.Type = type;
        ViewBag.Days = days; ViewBag.State = state;
        return View(result);
    }

    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var r = await matches.GetAsync(UserId, id, ct);
        if (r is null) return NotFound();
        ViewBag.Details = MatchRunService.ReadDetails(r.DetailsJson);
        ViewBag.Matching = MatchQueryService.ReadList(r.MatchingSkillsJson);
        ViewBag.Missing = MatchQueryService.ReadList(r.MissingSkillsJson);
        var (saved, dismissed) = await matches.StateOfAsync(UserId, r.JobId, ct);
        ViewBag.IsSaved = saved; ViewBag.IsDismissed = dismissed;
        return View(r);
    }
}
