using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers;

/// <summary>
/// Dla dewelopera → Błędy strony: the errors the site logged (AppError, written by ErrorLogWriter), the same one counted on one row,
/// open ones first. The developer reads what happened and where, and marks one solved; it opens again if it comes back.
/// </summary>
[Authorize(Policy = StaffRoles.DeveloperPolicy)]
public class AdminErrorsController : Controller
{
    private const int Shown = 100;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;

    public AdminErrorsController(IUnitOfWork unitOfWork, ILocalizationService localizer)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
    }

    public async Task<IActionResult> Index(string? tab = null)
    {
        var solved = tab == "solved";
        var rows = await _unitOfWork.Repository<AppError>().Query().AsNoTracking()
            .Where(e => solved ? e.ResolvedAt != null : e.ResolvedAt == null)
            .OrderByDescending(e => e.LastSeen)
            .Take(Shown)
            .ToListAsync();
        ViewData["Tab"] = solved ? "solved" : "open";
        return View(rows);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Resolve(int id)
    {
        var row = await _unitOfWork.Repository<AppError>().GetByIdAsync(id);
        if (row != null && row.ResolvedAt == null)
        {
            row.ResolvedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
            TempData["ErrorsNotice"] = _l["AdminErrors_Resolved"].ToString();
        }
        return RedirectToAction(nameof(Index));
    }
}
