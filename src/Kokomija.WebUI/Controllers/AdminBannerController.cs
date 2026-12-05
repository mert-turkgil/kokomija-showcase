using System.Security.Claims;
using System.Text.Json;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// The home page banner (admin roadmap 4.4): a list of slides with the state each one is in, and one form. Staff pick
/// where the button leads from the shop's own pages, photos are re-encoded to a sensible size, and dates are Polish
/// days. Text is stored per language; English is translated when left empty.
/// </summary>
[Authorize(Roles = StaffRoles.Content)]
public class AdminBannerController : Controller
{
    private const string Location = "Home";

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IWebHostEnvironment _environment;
    private readonly IAutoTranslationService _translation;
    private readonly ILogger<AdminBannerController> _logger;
    private readonly IHomeDoorsService _doors;
    private readonly IDeveloperRequestService _requests;

    public AdminBannerController(IUnitOfWork unitOfWork, ILocalizationService localizer, IWebHostEnvironment environment,
        IAutoTranslationService translation, ILogger<AdminBannerController> logger, IHomeDoorsService doors,
        IDeveloperRequestService requests)
    {
        _doors = doors;
        _requests = requests;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _environment = environment;
        _translation = translation;
        _logger = logger;
    }

    // ---------- The home page wardrobes (doors) ----------

    /// <summary>
    /// The two wardrobes (IHomeDoorsService): which categories they are, what hangs in each (one to three 3D objects) and the
    /// photo that may hang beside them, framed. A new 3D object is the developer's to add: a request from this page.
    /// </summary>
    public async Task<IActionResult> Doors()
    {
        var doors = (await _doors.GetAsync())
            .Select(c => new AdminDoorPhotoRow(c.Id, c.Name, WebImages.Existing(_environment, c.ImageUrl)))
            .ToList();
        var choices = (await _doors.ChoicesAsync()).Select(c => new AdminDoorChoice(c.Id, c.Name)).ToList();
        var requests = (await _requests.ListAsync(DeveloperRequestTopics.WardrobeObject, take: 10))
            .Select(r => new AdminDevRequestRow(r.Id, r.Details, r.RequestedBy, r.CreatedAt, r.DoneAt))
            .ToList();
        return View(new AdminDoorPhotosViewModel { Doors = doors, Choices = choices, Items = await _doors.ItemsAsync(), Requests = requests });
    }

    /// <summary>
    /// What hangs in one wardrobe: up to three slots, each an object and a colour; an empty slot is skipped. The first slot always
    /// holds something, so a wardrobe is never empty.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DoorItems(int door, string?[]? kind, string?[]? colour)
    {
        var items = Enumerable.Range(0, WardrobeItems.Max)
            .Select(i => string.IsNullOrEmpty(kind?.ElementAtOrDefault(i)) ? null
                : new WardrobeItem(kind![i]!, colour?.ElementAtOrDefault(i) ?? WardrobeItems.Colours.Keys.First()))
            .ToList();
        if (await _doors.SaveItemsAsync(door, items)) TempData["BannerNotice"] = _l["AdminWardrobe_ItemsSaved"].ToString();
        else TempData["BannerError"] = _l["AdminWardrobe_ItemsNone"].ToString();
        return Redirect(Url.Action(nameof(Doors)) + "#wardrobe-" + (door + 1));
    }

    /// <summary>A new 3D object, asked of the developer: saved (the developer page lists it) and e-mailed to them.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestObject(string? details)
    {
        var who = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? "?";
        var request = await _requests.CreateAsync(DeveloperRequestTopics.WardrobeObject, details,
            User.FindFirstValue(ClaimTypes.NameIdentifier), who);
        if (request == null) TempData["BannerError"] = string.Format(_l["AdminWardrobe_RequestEmpty"], IDeveloperRequestService.MaxLength);
        else TempData["BannerNotice"] = _l["AdminWardrobe_RequestSent"].ToString();
        return Redirect(Url.Action(nameof(Doors)) + "#wardrobe-request");
    }

    /// <summary>Which two menu categories are the doors. A photo belongs to its category, so it follows the choice.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DoorCategories(int first, int second)
    {
        if (await _doors.SaveAsync(first, second)) TempData["BannerNotice"] = _l["AdminDoor_CategoriesSaved"].ToString();
        else TempData["BannerError"] = _l["AdminDoor_CategoriesSame"].ToString();
        return RedirectToAction(nameof(Doors));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DoorUpload(int categoryId, IFormFile? photo)
    {
        var category = await DoorAsync(categoryId);
        if (category == null) return NotFound();

        if (photo is not { Length: > 0 })
        {
            TempData["BannerError"] = _l["Draft_PhotoNotImage"].ToString().Replace("{0}", string.Empty).Trim();
            return RedirectToAction(nameof(Doors));
        }
        if (photo.Length > ProductDraftService.MaxPhotoBytes)
        {
            TempData["BannerError"] = string.Format(_l["Draft_PhotoTooBig"], photo.FileName, ProductDraftService.MaxPhotoBytes / 1024 / 1024);
            return RedirectToAction(nameof(Doors));
        }

        var (folder, name) = NewDoorFile();
        try
        {
            await using var stream = photo.OpenReadStream();
            ImageProcessing.ResizeToJpeg(stream, Path.Combine(folder, name), 1800, 1800, 85, upscale: false);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "{File} is not a readable picture", photo.FileName);
            TempData["BannerError"] = PhotoMessages.Unreadable(_l, photo.FileName);
            return RedirectToAction(nameof(Doors));
        }

        await SetDoorPhotoAsync(category, name);
        return RedirectToAction(nameof(Doors));
    }

    /// <summary>A product's photo, copied: deleting the product deletes its photos, and the door's must stay.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DoorFromProduct(int categoryId, int productImageId)
    {
        var category = await DoorAsync(categoryId);
        var image = await _unitOfWork.Repository<ProductImage>().GetByIdAsync(productImageId);
        if (category == null || image == null) return NotFound();

        var source = WebImages.Existing(_environment, image.ImageUrl);
        if (source == null || source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            TempData["BannerError"] = _l["AdminDoor_PhotoMissing"].ToString();
            return RedirectToAction(nameof(Doors));
        }

        var (folder, name) = NewDoorFile();
        var sourcePath = Path.Combine(_environment.WebRootPath, source.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        ImageProcessing.ResizeToJpeg(sourcePath, Path.Combine(folder, name), 1800, 1800, 85, upscale: false);

        await SetDoorPhotoAsync(category, name);
        return RedirectToAction(nameof(Doors));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DoorRemove(int categoryId)
    {
        var category = await DoorAsync(categoryId);
        if (category == null) return NotFound();

        var old = category.ImageUrl;
        category.ImageUrl = null;
        await _unitOfWork.SaveChangesAsync();
        DeleteDoorFile(old);

        TempData["BannerNotice"] = _l["AdminDoor_Removed"].ToString();
        return RedirectToAction(nameof(Doors));
    }

    [HttpGet]
    public async Task<IActionResult> DoorProductPhotos(int id)
    {
        var images = await _unitOfWork.Repository<ProductImage>().FindAsync(i => i.ProductId == id);
        return Json(images
            .Select(i => new { id = i.Id, url = WebImages.Existing(_environment, i.ImageUrl) })
            .Where(i => i.url != null && i.url.StartsWith('/')));
    }

    private async Task<Category?> DoorAsync(int categoryId)
    {
        var isDoor = (await _doors.GetAsync()).Any(c => c.Id == categoryId);
        return isDoor ? await _unitOfWork.Categories.GetByIdAsync(categoryId) : null;
    }

    private (string Folder, string Name) NewDoorFile()
    {
        var folder = Path.Combine(_environment.WebRootPath, "img", "categories");
        Directory.CreateDirectory(folder);
        return (folder, $"{Guid.NewGuid():N}.jpg");
    }

    private async Task SetDoorPhotoAsync(Category category, string name)
    {
        var old = category.ImageUrl;
        category.ImageUrl = $"/img/categories/{name}";
        await _unitOfWork.SaveChangesAsync();
        DeleteDoorFile(old);
        TempData["BannerNotice"] = _l["AdminDoor_Saved"].ToString();
    }

    // Only our own uploads: a seeded path or a shared file is left alone
    private void DeleteDoorFile(string? url)
    {
        if (url == null || !url.StartsWith("/img/categories/", StringComparison.Ordinal)) return;
        var path = Path.Combine(_environment.WebRootPath, "img", "categories", Path.GetFileName(url));
        if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
    }

    public async Task<IActionResult> Index()
    {
        var all = (await _unitOfWork.CarouselSlides.GetAllAsync(s => s.Translations)).ToList();
        var now = DateTime.UtcNow;

        AdminBannerRow Row(CarouselSlide s) => new(
            s.Id,
            s.Translations.FirstOrDefault(t => t.CultureCode == "pl-PL")?.Title ?? s.Title,
            WebImages.Existing(_environment, s.ImagePath),
            !s.IsActive ? "hidden" : s.EndDate < now ? "ended" : s.StartDate > now ? "scheduled" : "shown",
            s.StartDate, s.EndDate);

        // The page follows the home page from the top: the banner, then the two wardrobes under it
        var doors = (await _doors.GetAsync())
            .Select(c => new AdminDoorPhotoRow(c.Id, c.Name, WebImages.Existing(_environment, c.ImageUrl)))
            .ToList();

        return View(new AdminBannerViewModel
        {
            Slides = all.Where(s => !s.IsDeleted).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).Select(Row).ToList(),
            Deleted = all.Where(s => s.IsDeleted).OrderByDescending(s => s.DeletedAt).Select(Row).ToList(),
            Doors = doors,
            DoorItems = await _doors.ItemsAsync()
        });
    }

    public async Task<IActionResult> Create()
    {
        var model = new AdminBannerFormViewModel { Destination = AdminBannerFormViewModel.AllProducts };
        await FillAsync(model);
        return View("Form", model);
    }

    public async Task<IActionResult> Edit(int id)
    {
        var slide = await _unitOfWork.CarouselSlides.GetByIdAsync(id, s => s.Translations);
        if (slide == null || slide.IsDeleted) return NotFound();

        var pl = slide.Translations.FirstOrDefault(t => t.CultureCode == "pl-PL");
        var en = slide.Translations.FirstOrDefault(t => t.CultureCode == "en-US");
        var model = new AdminBannerFormViewModel
        {
            Id = id,
            TitlePl = pl?.Title ?? slide.Title,
            SubtitlePl = pl?.Subtitle ?? slide.Subtitle,
            ButtonPl = pl?.ButtonText ?? slide.ButtonText,
            AltPl = pl?.ImageAlt ?? slide.ImageAlt,
            TitleEn = en?.Title,
            SubtitleEn = en?.Subtitle,
            ButtonEn = en?.ButtonText,
            IsActive = slide.IsActive,
            ShowFrom = slide.StartDate is DateTime from ? ShopClock.ToShopTime(from).Date : null,
            ShowTo = slide.EndDate is DateTime to ? ShopClock.ToShopTime(to).Date : null
        };
        (model.Destination, model.CustomUrl) = ReadDestination(pl ?? en, slide);
        await FillAsync(model, slide);
        return View("Form", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(40 * 1024 * 1024)]
    public async Task<IActionResult> Save(AdminBannerFormViewModel input, IFormFile? photo, IFormFile? phonePhoto, bool removePhonePhoto)
    {
        input.Errors = new();
        var slide = input.Id is int existingId ? await _unitOfWork.CarouselSlides.GetByIdAsync(existingId, s => s.Translations) : null;
        if (input.Id != null && slide == null) return NotFound();

        var title = input.TitlePl?.Trim() ?? string.Empty;
        if (title.Length == 0) input.Errors["TitlePl"] = _l["AdminBanner_TitleRequired"];
        else if (title.Length > 200) input.Errors["TitlePl"] = string.Format(_l["Draft_Error_NameTooLong"], 200);

        var custom = input.CustomUrl?.Trim();
        if (input.Destination == AdminBannerFormViewModel.CustomAddress && !IsSafeLink(custom))
            input.Errors["CustomUrl"] = _l["AdminBanner_AddressInvalid"];

        if (input.ShowFrom != null && input.ShowTo != null && input.ShowTo < input.ShowFrom)
            input.Errors["ShowTo"] = _l["AdminBanner_DatesReversed"];

        if (photo is not { Length: > 0 } && slide == null)
            input.Errors["Photo"] = _l["AdminBanner_PhotoRequired"];

        string? photoPath = null, phonePath = null;
        if (input.Errors.Count == 0)
        {
            if (photo is { Length: > 0 }) photoPath = await SavePhotoAsync(photo, 1920, 1200, "Photo", input);
            if (phonePhoto is { Length: > 0 }) phonePath = await SavePhotoAsync(phonePhoto, 900, 1200, "PhonePhoto", input);
        }

        if (input.Errors.Count > 0)
        {
            await FillAsync(input, slide);
            return View("Form", input);
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (slide == null)
        {
            slide = new CarouselSlide
            {
                Location = Location,
                ImagePath = photoPath!,
                DisplayOrder = await _unitOfWork.CarouselSlides.CountAsync(s => !s.IsDeleted),
                CreatedBy = userId,
                CreatedAt = DateTime.UtcNow
            };
            await _unitOfWork.CarouselSlides.AddAsync(slide);
        }
        else
        {
            slide.UpdatedBy = userId;
            slide.UpdatedAt = DateTime.UtcNow;
            if (photoPath != null)
            {
                // The tablet picture was cut from the old photo: without one the new photo is used
                slide.ImagePath = photoPath;
                slide.TabletImagePath = null;
            }
        }

        if (phonePath != null) slide.MobileImagePath = phonePath;
        else if (removePhonePhoto) slide.MobileImagePath = null;

        var altPl = string.IsNullOrWhiteSpace(input.AltPl) ? title : input.AltPl.Trim();
        slide.Title = title;
        slide.Subtitle = Clean(input.SubtitlePl);
        slide.ButtonText = Clean(input.ButtonPl);
        slide.ImageAlt = altPl;
        slide.IsActive = input.IsActive;
        slide.StartDate = DayStart(input.ShowFrom);
        slide.EndDate = DayEnd(input.ShowTo);
        await _unitOfWork.SaveChangesAsync();

        var failed = await SaveTranslationsAsync(slide, input, title, altPl, custom);
        TempData["BannerNotice"] = _l[failed ? "AdminCategory_SavedNoTranslation" : "AdminBanner_Saved"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(int id, int direction)
    {
        var slides = (await _unitOfWork.CarouselSlides.FindAsync(s => !s.IsDeleted)).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
        var index = slides.FindIndex(s => s.Id == id);
        if (index < 0) return NotFound();

        var target = index + Math.Sign(direction);
        if (target >= 0 && target < slides.Count)
        {
            (slides[index], slides[target]) = (slides[target], slides[index]);
            for (var i = 0; i < slides.Count; i++)
                slides[i].DisplayOrder = i;
            await _unitOfWork.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id)
    {
        var slide = await _unitOfWork.CarouselSlides.GetByIdAsync(id);
        if (slide == null) return NotFound();
        slide.IsActive = !slide.IsActive;
        slide.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        TempData["BannerNotice"] = _l[slide.IsActive ? "AdminBanner_ShownDone" : "AdminBanner_HiddenDone"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var slide = await _unitOfWork.CarouselSlides.GetByIdAsync(id);
        if (slide == null) return NotFound();
        slide.IsDeleted = true;
        slide.DeletedAt = DateTime.UtcNow;
        slide.DeletedBy = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "system";
        await _unitOfWork.SaveChangesAsync();
        TempData["BannerNotice"] = _l["AdminBanner_Deleted"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(int id)
    {
        var slide = await _unitOfWork.CarouselSlides.GetByIdAsync(id);
        if (slide == null) return NotFound();
        slide.IsDeleted = false;
        slide.DeletedAt = null;
        slide.DeletedBy = null;
        slide.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        TempData["BannerNotice"] = _l["AdminBanner_Restored"];
        return RedirectToAction(nameof(Index));
    }

    // ---------- helpers ----------

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // Polish days: "from" starts at midnight, "until" includes the whole day
    private static DateTime? DayStart(DateTime? day) =>
        day is DateTime d ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d.Date, DateTimeKind.Unspecified), ShopClock.Zone) : null;

    private static DateTime? DayEnd(DateTime? day) =>
        day is DateTime d ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Unspecified), ShopClock.Zone) : null;

    // Own pages or https only: this ends up in an href on the home page
    private static bool IsSafeLink(string? url) =>
        !string.IsNullOrWhiteSpace(url) && !url.Any(char.IsWhiteSpace)
        && ((url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\"))
            || (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(url, UriKind.Absolute, out _)));

    private static (string? Destination, string? Custom) ReadDestination(CarouselSlideTranslation? translation, CarouselSlide slide)
    {
        if (translation?.ControllerName == "Product" && translation.ActionName == "Category" && !string.IsNullOrEmpty(translation.RouteParameters))
        {
            var slug = JsonSerializer.Deserialize<Dictionary<string, string>>(translation.RouteParameters)?.GetValueOrDefault("slug");
            if (slug != null) return (AdminBannerFormViewModel.CategoryPrefix + slug, null);
        }
        if (translation?.ControllerName == "Product" && translation.ActionName == "Index")
            return (AdminBannerFormViewModel.AllProducts, null);

        var link = translation?.LinkUrl ?? slide.LinkUrl;
        return string.IsNullOrEmpty(link) ? (null, null) : (AdminBannerFormViewModel.CustomAddress, link);
    }

    private async Task FillAsync(AdminBannerFormViewModel model, CarouselSlide? slide = null)
    {
        model.PhotoUrl = WebImages.Existing(_environment, slide?.ImagePath);
        model.PhonePhotoUrl = WebImages.Existing(_environment, slide?.MobileImagePath);

        var categories = (await _unitOfWork.Categories.FindAsync(c => !c.IsDeleted && c.IsActive)).ToList();
        foreach (var top in categories.Where(c => c.ParentCategoryId == null).OrderBy(c => c.DisplayOrder))
        {
            model.Categories.Add(new(top.Slug, top.Name));
            foreach (var child in categories.Where(c => c.ParentCategoryId == top.Id).OrderBy(c => c.DisplayOrder))
                model.Categories.Add(new(child.Slug, $"{top.Name} / {child.Name}"));
        }
    }

    private async Task<string?> SavePhotoAsync(IFormFile photo, int width, int height, string field, AdminBannerFormViewModel input)
    {
        if (photo.Length > ProductDraftService.MaxPhotoBytes)
        {
            input.Errors[field] = string.Format(_l["Draft_PhotoTooBig"], photo.FileName, ProductDraftService.MaxPhotoBytes / 1024 / 1024);
            return null;
        }

        var folder = Path.Combine(_environment.WebRootPath, "img", "Carousel");
        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():N}.jpg";
        var path = Path.Combine(folder, name);
        try
        {
            await using var stream = photo.OpenReadStream();
            ImageProcessing.ResizeToJpeg(stream, path, width, height, 82, upscale: false);
            return $"/img/Carousel/{name}";
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "{File} is not a readable picture", photo.FileName);
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            input.Errors[field] = PhotoMessages.Unreadable(_l, photo.FileName);
            return null;
        }
    }

    /// <returns>True when English had to stay in Polish.</returns>
    private async Task<bool> SaveTranslationsAsync(CarouselSlide slide, AdminBannerFormViewModel input, string title, string alt, string? custom)
    {
        var english = new EnglishText(_translation, _logger);
        var titleEn = await english.FromAsync(input.TitleEn, title) ?? title;
        var subtitleEn = await english.FromAsync(input.SubtitleEn, slide.Subtitle);
        var buttonEn = await english.FromAsync(input.ButtonEn, slide.ButtonText);

        await Upsert("pl-PL", title, slide.Subtitle, slide.ButtonText, alt);
        await Upsert("en-US", titleEn, subtitleEn, buttonEn, alt == title ? titleEn : await english.FromAsync(null, alt) ?? alt);
        await _unitOfWork.SaveChangesAsync();
        return english.Failed;

        async Task Upsert(string culture, string text, string? subtitle, string? button, string imageAlt)
        {
            var row = slide.Translations.FirstOrDefault(t => t.CultureCode == culture);
            if (row == null)
            {
                row = new CarouselSlideTranslation { CarouselSlideId = slide.Id, CultureCode = culture, CreatedAt = DateTime.UtcNow };
                await _unitOfWork.CarouselSlideTranslations.AddAsync(row);
            }
            else
            {
                row.UpdatedAt = DateTime.UtcNow;
            }

            row.Title = text;
            row.Subtitle = subtitle;
            row.ButtonText = button;
            row.ImageAlt = imageAlt;
            row.LinkUrl = null;
            row.ControllerName = null;
            row.ActionName = null;
            row.AreaName = null;
            row.RouteParameters = null;

            if (input.Destination == AdminBannerFormViewModel.AllProducts)
            {
                row.ControllerName = "Product";
                row.ActionName = "Index";
            }
            else if (input.Destination?.StartsWith(AdminBannerFormViewModel.CategoryPrefix) == true)
            {
                row.ControllerName = "Product";
                row.ActionName = "Category";
                row.RouteParameters = JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["slug"] = input.Destination[AdminBannerFormViewModel.CategoryPrefix.Length..]
                });
            }
            else if (input.Destination == AdminBannerFormViewModel.CustomAddress)
            {
                row.LinkUrl = custom;
            }
        }
    }
}
