using System.Globalization;
using System.Text.RegularExpressions;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers;

/// <summary>
/// Sizes and colours staff can offer on products: add, rename, order, hide, and delete one nothing uses. A colour keeps its
/// Polish and English names here (Color.NamePl / NameEn), so a new colour no longer needs a developer to add wording.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public partial class AdminSizesColoursController : Controller
{
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Hex();

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IAutoTranslationService _translation;

    public AdminSizesColoursController(IUnitOfWork unitOfWork, ILocalizationService localizer, IAutoTranslationService translation)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
        _translation = translation;
    }

    public async Task<IActionResult> Index()
    {
        var variants = _unitOfWork.Repository<ProductVariant>().Query();
        var sizeUse = await variants.Where(v => v.SizeId != null).GroupBy(v => v.SizeId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var colourUse = await variants.Where(v => v.ColorId != null).GroupBy(v => v.ColorId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);

        var sizes = (await _unitOfWork.Sizes.GetAllAsync()).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id)
            .Select(s => new AdminSizeRow(s.Id, s.Name, s.IsActive, sizeUse.GetValueOrDefault(s.Id))).ToList();
        var colours = (await _unitOfWork.Colors.GetAllAsync()).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id)
            .Select(c => new AdminColourRow(c.Id, SwatchColours.NameIn(c, _l, "pl-PL"), SwatchColours.NameIn(c, _l, "en-US"), c.HexCode, c.IsActive, colourUse.GetValueOrDefault(c.Id)))
            .ToList();

        return View(new AdminSizesColoursViewModel { Sizes = sizes, Colours = colours });
    }

    // ---------- Colours ----------
    public IActionResult CreateColour() => View("ColourForm", new AdminColourFormViewModel());

    public async Task<IActionResult> EditColour(int id)
    {
        var colour = await _unitOfWork.Colors.GetByIdAsync(id);
        if (colour == null) return NotFound();
        return View("ColourForm", new AdminColourFormViewModel
        {
            Id = id,
            NamePl = SwatchColours.NameIn(colour, _l, "pl-PL"),
            NameEn = SwatchColours.NameIn(colour, _l, "en-US"),
            Hex = colour.HexCode
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveColour(AdminColourFormViewModel input)
    {
        input.NamePl = input.NamePl?.Trim();
        input.NameEn = input.NameEn?.Trim();
        input.Hex = input.Hex?.Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(input.NamePl)) input.Errors["NamePl"] = _l["AdminColour_NameRequired"];
        else if (input.NamePl.Length > 50) input.Errors["NamePl"] = _l["AdminColour_NameLong"];
        if (input.NameEn?.Length > 50) input.Errors["NameEn"] = _l["AdminColour_NameLong"];
        if (input.Hex == null || !Hex().IsMatch(input.Hex)) input.Errors["Hex"] = _l["AdminColour_HexInvalid"];

        var all = (await _unitOfWork.Colors.GetAllAsync()).ToList();
        if (input.NamePl is { Length: > 0 } pl && all.Any(c => c.Id != input.Id && string.Equals(SwatchColours.NameIn(c, _l, "pl-PL"), pl, StringComparison.CurrentCultureIgnoreCase)))
            input.Errors["NamePl"] = string.Format(_l["AdminColour_Exists"], pl);

        if (input.Errors.Count > 0) return View("ColourForm", input);

        // English left empty is translated, as elsewhere in the panel; if that fails the Polish name stands in
        if (string.IsNullOrEmpty(input.NameEn))
        {
            var translated = await _translation.TranslateAsync(input.NamePl!, "pl", "en");
            input.NameEn = translated.Success && !string.IsNullOrWhiteSpace(translated.TranslatedText) ? translated.TranslatedText.Trim() : input.NamePl;
        }

        Color colour;
        if (input.Id is int id)
        {
            colour = await _unitOfWork.Colors.GetByIdAsync(id) ?? throw new InvalidOperationException();
        }
        else
        {
            colour = new Color { DisplayOrder = all.Count == 0 ? 0 : all.Max(c => c.DisplayOrder) + 1, IsActive = true, CreatedAt = DateTime.UtcNow };
            // The stored name is a stable key; the names customers read are the two below
            colour.Name = UniqueKey(input.NameEn!, all);
            colour.DisplayName = input.NameEn;
            await _unitOfWork.Colors.AddAsync(colour);
        }
        colour.NamePl = input.NamePl;
        colour.NameEn = input.NameEn;
        colour.HexCode = input.Hex!;
        await _unitOfWork.SaveChangesAsync();

        TempData["SizesNotice"] = string.Format(_l[input.Id == null ? "AdminColour_Added" : "AdminColour_Saved"], input.NamePl);
        return RedirectToAction(nameof(Index));
    }

    private static string UniqueKey(string english, List<Color> all)
    {
        var key = new string(english.Where(char.IsLetterOrDigit).ToArray());
        if (key.Length == 0) key = "Colour";
        key = key.Length > 40 ? key[..40] : key;
        var candidate = key;
        for (var n = 2; all.Any(c => string.Equals(c.Name, candidate, StringComparison.OrdinalIgnoreCase)); n++)
            candidate = $"{key}{n}";
        return candidate;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveColour(int id, int direction)
    {
        var list = (await _unitOfWork.Colors.GetAllAsync()).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();
        if (Swap(list, list.FindIndex(c => c.Id == id), direction))
        {
            for (var i = 0; i < list.Count; i++) list[i].DisplayOrder = i;
            await _unitOfWork.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleColour(int id)
    {
        var colour = await _unitOfWork.Colors.GetByIdAsync(id);
        if (colour == null) return NotFound();
        colour.IsActive = !colour.IsActive;
        await _unitOfWork.SaveChangesAsync();
        TempData["SizesNotice"] = string.Format(_l[colour.IsActive ? "AdminSizes_ShownDone" : "AdminSizes_HiddenDone"], SwatchColours.LocalName(colour, _l));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteColour(int id)
    {
        var colour = await _unitOfWork.Colors.GetByIdAsync(id);
        if (colour == null) return NotFound();

        // A colour on any product stays: its variants and orders point at it. Hiding takes it out of new products.
        var used = await _unitOfWork.Repository<ProductVariant>().CountAsync(v => v.ColorId == id)
                   + await _unitOfWork.Repository<ProductColor>().CountAsync(p => p.ColorId == id);
        if (used > 0)
        {
            TempData["SizesError"] = string.Format(_l["AdminSizes_InUse"], SwatchColours.LocalName(colour, _l));
            return RedirectToAction(nameof(Index));
        }
        _unitOfWork.Colors.Remove(colour);
        await _unitOfWork.SaveChangesAsync();
        TempData["SizesNotice"] = string.Format(_l["AdminSizes_Deleted"], SwatchColours.LocalName(colour, _l));
        return RedirectToAction(nameof(Index));
    }

    // ---------- Sizes ----------
    public IActionResult CreateSize() => View("SizeForm", new AdminSizeFormViewModel());

    public async Task<IActionResult> EditSize(int id)
    {
        var size = await _unitOfWork.Sizes.GetByIdAsync(id);
        if (size == null) return NotFound();
        return View("SizeForm", new AdminSizeFormViewModel { Id = id, Name = size.Name });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSize(AdminSizeFormViewModel input)
    {
        input.Name = input.Name?.Trim();
        if (string.IsNullOrEmpty(input.Name)) input.Errors["Name"] = _l["AdminSize_NameRequired"];
        else if (input.Name.Length > 10) input.Errors["Name"] = _l["AdminSize_NameLong"];

        var all = (await _unitOfWork.Sizes.GetAllAsync()).ToList();
        if (input.Name is { Length: > 0 } name && all.Any(s => s.Id != input.Id && string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            input.Errors["Name"] = string.Format(_l["AdminSize_Exists"], name);

        if (input.Errors.Count > 0) return View("SizeForm", input);

        if (input.Id is int id)
        {
            var size = await _unitOfWork.Sizes.GetByIdAsync(id);
            if (size == null) return NotFound();
            size.Name = input.Name!;
        }
        else
        {
            await _unitOfWork.Sizes.AddAsync(new Size
            {
                Name = input.Name!,
                DisplayOrder = all.Count == 0 ? 0 : all.Max(s => s.DisplayOrder) + 1,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            });
        }
        await _unitOfWork.SaveChangesAsync();

        TempData["SizesNotice"] = string.Format(_l[input.Id == null ? "AdminSize_Added" : "AdminSize_Saved"], input.Name);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveSize(int id, int direction)
    {
        var list = (await _unitOfWork.Sizes.GetAllAsync()).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
        if (Swap(list, list.FindIndex(s => s.Id == id), direction))
        {
            for (var i = 0; i < list.Count; i++) list[i].DisplayOrder = i;
            await _unitOfWork.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleSize(int id)
    {
        var size = await _unitOfWork.Sizes.GetByIdAsync(id);
        if (size == null) return NotFound();
        size.IsActive = !size.IsActive;
        await _unitOfWork.SaveChangesAsync();
        TempData["SizesNotice"] = string.Format(_l[size.IsActive ? "AdminSizes_ShownDone" : "AdminSizes_HiddenDone"], size.Name);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSize(int id)
    {
        var size = await _unitOfWork.Sizes.GetByIdAsync(id);
        if (size == null) return NotFound();

        var used = await _unitOfWork.Repository<ProductVariant>().CountAsync(v => v.SizeId == id)
                   + await _unitOfWork.Repository<ProductSize>().CountAsync(p => p.SizeId == id);
        if (used > 0)
        {
            TempData["SizesError"] = string.Format(_l["AdminSizes_InUse"], size.Name);
            return RedirectToAction(nameof(Index));
        }
        _unitOfWork.Sizes.Remove(size);
        await _unitOfWork.SaveChangesAsync();
        TempData["SizesNotice"] = string.Format(_l["AdminSizes_Deleted"], size.Name);
        return RedirectToAction(nameof(Index));
    }

    private static bool Swap<T>(List<T> list, int index, int direction)
    {
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= list.Count) return false;
        (list[index], list[target]) = (list[target], list[index]);
        return true;
    }
}
