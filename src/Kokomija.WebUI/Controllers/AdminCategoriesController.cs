using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Categories for the shop staff (admin roadmap 4.4): the tree with real product counts, order set with up and down
/// buttons, and one form for adding and changing. Staff write Polish; the web address is generated (and kept when
/// the name changes, because links know it), English is translated when left empty, and photos are re-encoded.
/// Two levels only: main categories and their subcategories. The top bar holds <see cref="ShopMenu.TopBar"/> main categories;
/// every one of them is on the home page and the shop page anyway. Deleting is for good (<see cref="CategoryRemoval"/>).
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminCategoriesController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IWebHostEnvironment _environment;
    private readonly IAutoTranslationService _translation;
    private readonly ILogger<AdminCategoriesController> _logger;
    private readonly ICategoryRemoval _removal;

    public AdminCategoriesController(IUnitOfWork unitOfWork, ILocalizationService localizer, IWebHostEnvironment environment,
        IAutoTranslationService translation, ILogger<AdminCategoriesController> logger, ICategoryRemoval removal)
    {
        _removal = removal;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _environment = environment;
        _translation = translation;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        var all = (await _unitOfWork.Categories.GetAllAsync(c => c.Translations)).ToList();
        var counts = await _unitOfWork.Products.CountByCategoryAsync();

        var mains = all.Where(c => !c.IsDeleted && c.ParentCategoryId == null).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();
        // What the shop's top bar shows: the shown ones the owner put there, in the places chosen in Menu i kategorie, as many as fit
        var order = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == ShopMenu.SettingsCategory && s.Key == ShopMenu.TopBarKey)).FirstOrDefault();
        var topBar = ShopMenu.Bar(mains.Where(c => c.IsActive), c => c.Id, c => c.ShowInNavbar, ShopMenu.ParseIds(order?.Value));

        AdminCategoryRow Row(Category c, List<AdminCategoryRow> children) => new(
            c.Id, c.Name, WebImages.Existing(_environment, c.ImageUrl),
            counts.GetValueOrDefault(c.Id) + children.Sum(k => k.Products),
            c.IsActive, c.ShowInNavbar, c.Translations.Any(t => t.CultureCode == "en-US"), children,
            topBar.Contains(c));

        var model = new AdminCategoriesViewModel
        {
            Categories = mains
                .Select(c => Row(c, all.Where(k => !k.IsDeleted && k.ParentCategoryId == c.Id)
                    .OrderBy(k => k.DisplayOrder).ThenBy(k => k.Id).Select(k => Row(k, new())).ToList()))
                .ToList(),
            TopBar = topBar.Select(c => c.Name).ToList()
        };
        return View(model);
    }

    public async Task<IActionResult> Create(int? parentId = null)
    {
        // A new main category goes in the top bar only while there is room
        var model = new AdminCategoryFormViewModel
        {
            ParentId = parentId,
            ShowInNavbar = parentId != null || (await TopBarOthersAsync(null)).Count < ShopMenu.TopBar
        };
        await FillParentsAsync(model);
        return View("Form", model);
    }

    public async Task<IActionResult> Edit(int id)
    {
        var category = await _unitOfWork.Categories.GetByIdAsync(id, c => c.Translations);
        if (category == null || category.IsDeleted) return NotFound();

        var pl = category.Translations.FirstOrDefault(t => t.CultureCode == "pl-PL");
        var en = category.Translations.FirstOrDefault(t => t.CultureCode == "en-US");
        var model = new AdminCategoryFormViewModel
        {
            Id = id,
            NamePl = pl?.Name ?? category.Name,
            DescriptionPl = pl?.Description ?? category.Description,
            NameEn = en?.Name,
            DescriptionEn = en?.Description,
            ParentId = category.ParentCategoryId,
            ShowInNavbar = category.ShowInNavbar,
            IsActive = category.IsActive,
            PhotoUrl = WebImages.Existing(_environment, category.ImageUrl),
            HasChildren = await _unitOfWork.Categories.AnyAsync(c => c.ParentCategoryId == id && !c.IsDeleted)
        };
        await FillParentsAsync(model);
        return View("Form", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(30 * 1024 * 1024)]
    public async Task<IActionResult> Save(AdminCategoryFormViewModel input, IFormFile? photo, bool removePhoto)
    {
        input.Errors = new();
        var category = input.Id is int existingId ? await _unitOfWork.Categories.GetByIdAsync(existingId, c => c.Translations) : null;
        if (input.Id != null && category == null) return NotFound();

        var namePl = input.NamePl?.Trim() ?? string.Empty;
        if (namePl.Length == 0) input.Errors["NamePl"] = _l["AdminCategory_NameRequired"];
        else if (namePl.Length > 100) input.Errors["NamePl"] = string.Format(_l["Draft_Error_NameTooLong"], 100);
        else if (await _unitOfWork.Categories.AnyAsync(c => c.Name == namePl && c.Id != (input.Id ?? 0) && !c.IsDeleted))
            input.Errors["NamePl"] = _l["AdminCategory_NameTaken"];

        // Two levels only: a parent must be a main category, and a category with subcategories can't become one
        if (input.ParentId is int parentId)
        {
            var parent = await _unitOfWork.Categories.GetByIdAsync(parentId);
            var hasChildren = input.Id != null && await _unitOfWork.Categories.AnyAsync(c => c.ParentCategoryId == input.Id && !c.IsDeleted);
            if (parent == null || parent.IsDeleted || parent.ParentCategoryId != null || parentId == input.Id || hasChildren)
                input.Errors["ParentId"] = _l["AdminCategory_ParentInvalid"];
        }
        else if (input.ShowInNavbar)
        {
            // The top bar has room for four: a fifth would push into the logo. One already there keeps its place.
            var alreadyThere = category is { ParentCategoryId: null, ShowInNavbar: true };
            var others = await TopBarOthersAsync(input.Id);
            if (!ShopMenu.HasRoom(alreadyThere, others.Count))
                input.Errors["ShowInNavbar"] = string.Format(_l["AdminCategory_TopBarFull"], ShopMenu.TopBar, string.Join(", ", others));
        }

        string? photoPath = null;
        if (photo is { Length: > 0 } && input.Errors.Count == 0)
        {
            if (photo.Length > ProductDraftService.MaxPhotoBytes)
                input.Errors["Photo"] = string.Format(_l["Draft_PhotoTooBig"], photo.FileName, ProductDraftService.MaxPhotoBytes / 1024 / 1024);
            else
                photoPath = await SavePhotoAsync(photo, input);
        }

        if (input.Errors.Count > 0)
        {
            input.PhotoUrl = WebImages.Existing(_environment, category?.ImageUrl);
            input.HasChildren = input.Id != null && await _unitOfWork.Categories.AnyAsync(c => c.ParentCategoryId == input.Id && !c.IsDeleted);
            await FillParentsAsync(input);
            return View("Form", input);
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (category == null)
        {
            var siblings = await _unitOfWork.Categories.CountAsync(c => c.ParentCategoryId == input.ParentId && !c.IsDeleted);
            category = new Category
            {
                Slug = await UniqueSlugAsync(Slugs.From(namePl)),
                DisplayOrder = siblings,
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow
            };
            await _unitOfWork.Categories.AddAsync(category);
        }
        else
        {
            category.UpdatedBy = userId;
            category.UpdatedAt = DateTime.UtcNow;
        }

        category.Name = namePl;
        category.Description = string.IsNullOrWhiteSpace(input.DescriptionPl) ? null : input.DescriptionPl.Trim();
        category.ParentCategoryId = input.ParentId;
        category.ShowInNavbar = input.ShowInNavbar;
        category.IsActive = input.IsActive;
        var oldPhoto = category.ImageUrl;
        if (photoPath != null) category.ImageUrl = photoPath;
        else if (removePhoto) category.ImageUrl = null;
        await _unitOfWork.SaveChangesAsync();

        // A replaced or removed photo leaves the server too
        if (oldPhoto != null && oldPhoto != category.ImageUrl && !await _unitOfWork.Categories.AnyAsync(c => c.ImageUrl == oldPhoto))
        {
            try { CategoryPhotos.Delete(_environment.WebRootPath, oldPhoto); }
            catch (IOException ex) { _logger.LogWarning(ex, "Could not delete the replaced category photo {Photo}", oldPhoto); }
        }

        var translationFailed = await SaveTranslationsAsync(category, input.NameEn, input.DescriptionEn);
        TempData["CategoriesNotice"] = _l[translationFailed ? "AdminCategory_SavedNoTranslation" : "AdminCategory_Saved"];
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Fills in English for every category that has none, so English pages stop showing Polish names.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TranslateMissing()
    {
        var missing = (await _unitOfWork.Categories.GetAllAsync(c => c.Translations))
            .Where(c => !c.IsDeleted && c.Translations.All(t => t.CultureCode != "en-US")).ToList();

        var failed = 0;
        foreach (var category in missing)
            if (await SaveTranslationsAsync(category, null, null)) failed++;

        TempData[failed == 0 ? "CategoriesNotice" : "CategoriesError"] = failed == 0
            ? string.Format(_l["AdminCategories_Translated"], missing.Count)
            : _l["AdminCategory_SavedNoTranslation"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(int id, int direction)
    {
        var category = await _unitOfWork.Categories.GetByIdAsync(id);
        if (category == null) return NotFound();

        var siblings = (await _unitOfWork.Categories.FindAsync(c => c.ParentCategoryId == category.ParentCategoryId && !c.IsDeleted))
            .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();
        var index = siblings.FindIndex(c => c.Id == id);
        var target = index + Math.Sign(direction);
        if (target >= 0 && target < siblings.Count)
        {
            (siblings[index], siblings[target]) = (siblings[target], siblings[index]);
            for (var i = 0; i < siblings.Count; i++)
                siblings[i].DisplayOrder = i;
            await _unitOfWork.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id)
    {
        var category = await _unitOfWork.Categories.GetByIdAsync(id);
        if (category == null) return NotFound();
        category.IsActive = !category.IsActive;
        category.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        TempData["CategoriesNotice"] = string.Format(_l[category.IsActive ? "AdminCategory_ShownDone" : "AdminCategory_HiddenDone"], category.Name);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Deletes a category for good (<see cref="CategoryRemoval"/>): its subcategories go with it, their products are left
    /// without a category and their photos leave the server. The confirm dialog says all of that first.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var removed = await _removal.DeleteAsync(id, User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "system");
        if (removed == null) return NotFound();

        TempData["CategoriesNotice"] = string.Format(_l["AdminCategory_Deleted"], removed.Name);
        if (removed.Products > 0) TempData["CategoriesOrphans"] = removed.Products;
        return RedirectToAction(nameof(Index));
    }

    // ---------- helpers ----------

    /// <summary>The other main categories the owner put in the top bar, in the menu's order (shown or hidden: both take room).</summary>
    private async Task<List<string>> TopBarOthersAsync(int? exceptId) =>
        (await _unitOfWork.Categories.FindAsync(c => c.ParentCategoryId == null && c.ShowInNavbar && !c.IsDeleted && c.Id != (exceptId ?? 0)))
            .OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).Select(c => c.Name).ToList();

    private async Task FillParentsAsync(AdminCategoryFormViewModel model)
    {
        model.Parents = (await _unitOfWork.Categories.FindAsync(c => c.ParentCategoryId == null && !c.IsDeleted && c.Id != (model.Id ?? 0)))
            .OrderBy(c => c.DisplayOrder).Select(c => new DraftCategoryOption(c.Id, c.Name, true)).ToList();
    }

    private async Task<string?> SavePhotoAsync(IFormFile photo, AdminCategoryFormViewModel input)
    {
        var folder = Path.Combine(_environment.WebRootPath, "img", "categories");
        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():N}.jpg";
        var path = Path.Combine(folder, name);
        try
        {
            await using var stream = photo.OpenReadStream();
            ImageProcessing.ResizeToJpeg(stream, path, 1800, 1800, 85, upscale: false);
            return $"/img/categories/{name}";
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "{File} is not a readable picture", photo.FileName);
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            input.Errors["Photo"] = PhotoMessages.Unreadable(_l, photo.FileName);
            return null;
        }
    }

    private Task<string> UniqueSlugAsync(string slug) =>
        Slugs.UniqueAsync(string.IsNullOrEmpty(slug) ? "kategoria" : slug, async candidate =>
            await _unitOfWork.Categories.AnyAsync(c => c.Slug == candidate)
            || await _unitOfWork.CategoryTranslations.AnyAsync(t => t.Slug == candidate));

    /// <returns>True when English had to stay in Polish.</returns>
    private async Task<bool> SaveTranslationsAsync(Category category, string? nameEn, string? descriptionEn)
    {
        var english = new EnglishText(_translation, _logger);
        var translations = (await _unitOfWork.CategoryTranslations.FindAsync(t => t.CategoryId == category.Id)).ToList();

        await Upsert("pl-PL", category.Name, category.Description);
        await Upsert("en-US", await english.FromAsync(nameEn, category.Name) ?? category.Name, await english.FromAsync(descriptionEn, category.Description));
        await _unitOfWork.SaveChangesAsync();
        return english.Failed;

        async Task Upsert(string culture, string name, string? description)
        {
            var row = translations.FirstOrDefault(t => t.CultureCode == culture);
            if (row != null)
            {
                row.Name = name;
                row.Description = description;
                return;
            }
            await _unitOfWork.CategoryTranslations.AddAsync(new CategoryTranslation
            {
                CategoryId = category.Id,
                CultureCode = culture,
                Name = name,
                Description = description,
                Slug = culture == "pl-PL" ? category.Slug : await UniqueSlugAsync(Slugs.From(name)),
                CreatedAt = DateTime.UtcNow
            });
        }
    }
}
