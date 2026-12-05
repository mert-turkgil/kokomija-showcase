using System.Text.RegularExpressions;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// The shop's fixed wording (admin roadmap 4.5): find a sentence and change it in Polish or English. A change is live on
/// the next page load. A text that loses a {0} is refused, because the page that prints it would stop working.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminTranslationsController : Controller
{
    private const int PageSize = 25;

    private readonly ITranslationManagementService _translations;
    private readonly ILocalizationService _l;
    private readonly IWordingOverrides _overrides;

    public AdminTranslationsController(ITranslationManagementService translations, ILocalizationService localizer, IWordingOverrides overrides)
    {
        _translations = translations;
        _l = localizer;
        _overrides = overrides;
    }

    // What the shop shows: the text changed here, else the resx file's own
    private List<TranslationKeyInfo> Effective(IEnumerable<TranslationKeyInfo> rows) => rows.Select(r => new TranslationKeyInfo
    {
        Key = r.Key,
        ResourceFile = r.ResourceFile,
        Comment = r.Comment,
        PolishValue = _overrides.Find(r.ResourceFile, "pl-PL", r.Key) ?? r.PolishValue,
        EnglishValue = _overrides.Find(r.ResourceFile, "en-US", r.Key) ?? r.EnglishValue,
    }).ToList();

    public async Task<IActionResult> Index(string? q = null, string? file = null, int page = 1)
    {
        var files = await _translations.GetAllTranslationFilesAsync();
        var query = q?.Trim();
        var chosen = files.Any(f => f.FileName == file) ? file : null;

        List<TranslationKeyInfo> rows = new();
        if (!string.IsNullOrEmpty(query)) rows = Effective(await _translations.SearchTranslationsAsync(query, chosen));
        else if (chosen != null) rows = Effective(await _translations.GetTranslationsByFileAsync(chosen));

        var pages = Math.Max(1, (int)Math.Ceiling(rows.Count / (double)PageSize));
        page = Math.Clamp(page, 1, pages);

        return View(new AdminTranslationsViewModel
        {
            Query = query,
            File = chosen,
            Files = files,
            Total = rows.Count,
            Page = page,
            Pages = pages,
            Rows = rows.Skip((page - 1) * PageSize).Take(PageSize).ToList(),
            Changed = rows.Select(r => r.ResourceFile).Distinct().SelectMany(f => _overrides.ChangedKeys(f).Select(k => f + "|" + k)).ToHashSet(),
            KeyCount = files.Sum(f => f.KeyCount)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(string resourceFile, string key, string? polish, string? english, string? q, string? file, int page = 1)
    {
        var back = new { q, file, page };
        var original = (await _translations.GetTranslationsByFileAsync(resourceFile)).FirstOrDefault(r => r.Key == key);
        if (original == null) return NotFound();
        var current = Effective(new[] { original })[0];

        if (string.IsNullOrWhiteSpace(polish) || string.IsNullOrWhiteSpace(english))
        {
            TempData["TranslationsError"] = string.Format(_l["AdminTranslations_Empty"], key);
            return RedirectToAction(nameof(Index), back);
        }

        // Same {0}-style slots as before: pages fill these in, and a missing one breaks them
        if (!Slots(polish).SetEquals(Slots(current.PolishValue)) || !Slots(english).SetEquals(Slots(current.EnglishValue)))
        {
            TempData["TranslationsError"] = string.Format(_l["AdminTranslations_SlotsChanged"], string.Join(" ", Slots(current.PolishValue)));
            return RedirectToAction(nameof(Index), back);
        }

        // Kept in the database (a deploy uploads the repository's resx files and would undo a change written there); the same text
        // as the file's own leaves nothing to keep
        try
        {
            var who = User.Identity?.Name;
            if (polish != current.PolishValue) await _overrides.SetAsync(resourceFile, key, "pl-PL", polish, who);
            if (english != current.EnglishValue) await _overrides.SetAsync(resourceFile, key, "en-US", english, who);
            if (polish == original.PolishValue && english == original.EnglishValue) await _overrides.RemoveAsync(resourceFile, key);
            TempData["TranslationsNotice"] = _l["AdminTranslations_Saved"];
        }
        catch (Exception)
        {
            TempData["TranslationsError"] = _l["AdminTranslations_SaveFailed"];
        }
        return RedirectToAction(nameof(Index), back);
    }

    /// <summary>Back to the text the shop's files hold (both languages).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(string resourceFile, string key, string? q, string? file, int page = 1)
    {
        await _overrides.RemoveAsync(resourceFile, key);
        TempData["TranslationsNotice"] = string.Format(_l["AdminTranslations_Restored"], key);
        return RedirectToAction(nameof(Index), new { q, file, page });
    }

    private static HashSet<string> Slots(string text) => Regex.Matches(text, @"\{\d+[^}]*\}").Select(m => m.Value).ToHashSet();
}
