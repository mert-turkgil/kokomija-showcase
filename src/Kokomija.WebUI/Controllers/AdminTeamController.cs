using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Ustawienia sklepu → Zespół: who works in the panel and at what level (each on their own account; access is given on the
/// person's customer page), and the record of who did what (StaffAction), everyone's or one person's, newest first.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminTeamController : Controller
{
    private readonly IStaffActivity _activity;

    public AdminTeamController(IStaffActivity activity) => _activity = activity;

    public async Task<IActionResult> Index(string? user = null, int page = 1)
    {
        var team = await _activity.TeamAsync();
        var (rows, more) = await _activity.PageAsync(user, page);
        return View(new AdminTeamViewModel(team, rows, more, Math.Max(1, page), user,
            team.FirstOrDefault(m => m.UserId == user)?.Name ?? rows.FirstOrDefault()?.Who));
    }
}

/// <param name="Person">The person whose history is shown (?user=), or null for everyone's.</param>
public record AdminTeamViewModel(IReadOnlyList<TeamMember> Team, IReadOnlyList<StaffActionRow> Rows, bool More, int Page,
    string? Person, string? PersonName);
