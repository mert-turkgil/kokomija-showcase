using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers;

/// <summary>
/// Changing a product, one task per screen (admin roadmap 4.2): name and description, price, photos, sizes and
/// stock, size guide. Each section posts only its own fields. A new price applies to every variant (checkout charges
/// the variant's price) and is written to the price history; Stripe gets the new name, price and photos when it is
/// reachable, but the shop never waits for it.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
[Route("AdminProduct/Edit/{id:int}")]
public class AdminProductEditController : Controller
{
    private const decimal MaxPrice = 100_000m;
    private const int MaxStock = 100_000;
    private const int MaxGuideColumns = 6;

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IWebHostEnvironment _environment;
    private readonly IProductDraftService _drafts;
    private readonly IProductImageService _images;
    private readonly IAdminWorkService _work;
    private readonly ILogger<AdminProductEditController> _logger;

    public AdminProductEditController(IUnitOfWork unitOfWork, ILocalizationService localizer, IWebHostEnvironment environment,
        IProductDraftService drafts, IProductImageService images, IAdminWorkService work, ILogger<AdminProductEditController> logger)
    {
        _work = work;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _environment = environment;
        _drafts = drafts;
        _images = images;
        _logger = logger;
    }

    [HttpGet("")]
    [HttpGet("{section}")]
    public async Task<IActionResult> Index(int id, string? section = null)
    {
        var model = await LoadAsync(id, section);
        if (model == null) return NotFound();
        model.Notice = TempData["EditNotice"] as string;
        model.Error = TempData["EditError"] as string;
        return View("Index", model);
    }

    // ---------- Name and description ----------
    [HttpPost("details")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDetails(int id, string? namePl, string? descriptionPl, string? nameEn, string? descriptionEn, int? categoryId, string? eanCode)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null) return NotFound();

        namePl = namePl?.Trim() ?? string.Empty;
        var errors = new Dictionary<string, string>();
        if (namePl.Length == 0) errors["NamePl"] = _l["Draft_Error_NameRequired"];
        else if (namePl.Length > 200) errors["NamePl"] = string.Format(_l["Draft_Error_NameTooLong"], 200);
        else if (await _unitOfWork.Products.AnyAsync(p => p.Name == namePl && p.Id != id)) errors["NamePl"] = _l["Draft_Error_NameTaken"];
        if (string.IsNullOrWhiteSpace(descriptionPl)) errors["DescriptionPl"] = _l["Draft_Error_DescriptionRequired"];
        if (categoryId == null || !await _unitOfWork.Categories.AnyAsync(c => c.Id == categoryId && !c.IsDeleted))
            errors["CategoryId"] = _l["Draft_Error_CategoryRequired"];
        eanCode = Gtin.Clean(eanCode);
        // A code already stored isn't checked again: older products carry made-up codes, and fixing the name mustn't depend on them
        var unchanged = eanCode == Gtin.Clean(product.EanCode);
        if (eanCode != null && !unchanged && !Gtin.IsValid(eanCode))
            errors["EanCode"] = _l[eanCode.Length is 8 or 12 or 13 or 14 && eanCode.All(char.IsAsciiDigit) ? "AdminEan_CheckDigit" : "AdminEdit_EanInvalid"];
        else if (eanCode != null && !unchanged && await _unitOfWork.Repository<ProductVariant>().AnyAsync(v => v.EanCode == eanCode))
            errors["EanCode"] = string.Format(_l["AdminEan_Taken"], eanCode);

        if (errors.Count > 0)
        {
            var model = (await LoadAsync(id, "details"))!;
            model.Errors = errors;
            (model.NamePl, model.DescriptionPl, model.NameEn, model.DescriptionEn, model.CategoryId, model.EanCode) =
                (namePl, descriptionPl ?? string.Empty, nameEn, descriptionEn, categoryId, eanCode);
            return View("Index", model);
        }

        product.Name = namePl;
        product.Description = descriptionPl!.Trim();
        product.CategoryId = categoryId;
        product.EanCode = eanCode;
        product.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Products.Update(product);

        var translations = (await _unitOfWork.Repository<ProductTranslation>().FindAsync(t => t.ProductId == id)).ToList();
        await UpsertTranslationAsync(translations, id, "pl-PL", namePl, product.Description);
        if (!string.IsNullOrWhiteSpace(nameEn))
            await UpsertTranslationAsync(translations, id, "en-US", nameEn.Trim(), descriptionEn?.Trim() ?? string.Empty);
        await _unitOfWork.SaveChangesAsync();

        await TryStripeAsync(product, () => new Stripe.ProductService().UpdateAsync(product.StripeProductId,
            new Stripe.ProductUpdateOptions { Name = product.Name, Description = product.Description }));
        return Saved(id, "details");
    }

    // ---------- Price ----------
    [HttpPost("price")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePrice(int id, string? price, bool forBusiness, string? businessPrice, int minBusinessQuantity, bool businessOnly)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null) return NotFound();

        var newPrice = ParseMoney(price);
        var newBusiness = forBusiness ? ParseMoney(businessPrice) : null;
        var errors = new Dictionary<string, string>();
        if (newPrice is not > 0 || newPrice > MaxPrice) errors["Price"] = _l["Draft_Error_PriceRequired"];
        if (forBusiness && !string.IsNullOrWhiteSpace(businessPrice) && newBusiness is not > 0) errors["BusinessPrice"] = _l["Draft_Error_BusinessPriceInvalid"];
        if (businessOnly && forBusiness && newBusiness == null) errors["BusinessPrice"] = _l["Draft_Error_BusinessOnlyNeedsPrice"];
        if (minBusinessQuantity is < 0 or > 10_000) errors["MinBusinessQuantity"] = _l["Draft_Error_MinQuantity"];
        if (errors.Count > 0)
        {
            var model = (await LoadAsync(id, "price"))!;
            model.Errors = errors;
            model.ForBusiness = forBusiness;
            model.MinBusinessQuantity = minBusinessQuantity;
            model.BusinessOnly = businessOnly;
            return View("Index", model);
        }

        var variants = (await _unitOfWork.Repository<ProductVariant>().FindAsync(v => v.ProductId == id)).ToList();
        var oldPrice = product.Price;
        if (oldPrice != newPrice || variants.Any(v => v.Price != newPrice))
        {
            await _unitOfWork.Repository<ProductPriceHistory>().AddAsync(new ProductPriceHistory
            {
                ProductId = id,
                OldPrice = oldPrice,
                NewPrice = newPrice!.Value,
                Reason = _l["AdminEdit_PriceReason"],
                ChangedBy = User.FindFirstValue(ClaimTypes.NameIdentifier),
                ChangedAt = DateTime.UtcNow
            });
            product.Price = newPrice.Value;
            foreach (var variant in variants)
            {
                variant.Price = newPrice.Value;
                variant.UpdatedAt = DateTime.UtcNow;
            }
        }

        product.IsAvailableForBusiness = forBusiness;
        product.BusinessPrice = newBusiness;
        product.MinBusinessQuantity = forBusiness ? minBusinessQuantity : 0;
        product.IsBusinessOnly = forBusiness && businessOnly;
        product.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Products.Update(product);
        await _unitOfWork.SaveChangesAsync();

        // Stripe keeps a copy of the catalogue: one price per product, shared by its variants (checkout sends its own amounts)
        if (oldPrice != product.Price)
        {
            await TryStripeAsync(product, async () =>
            {
                var created = await new Stripe.PriceService().CreateAsync(new Stripe.PriceCreateOptions
                    { Product = product.StripeProductId, UnitAmount = Money.ToMinorUnits(product.Price), Currency = "pln", TaxBehavior = "exclusive" });
                if (!string.IsNullOrEmpty(product.StripePriceId))
                    await new Stripe.PriceService().UpdateAsync(product.StripePriceId, new Stripe.PriceUpdateOptions { Active = false });
                product.StripePriceId = created.Id;
                foreach (var variant in variants) variant.StripePriceId = created.Id;
                await _unitOfWork.SaveChangesAsync();
            });
        }
        return Saved(id, "price");
    }

    // ---------- Photos ----------
    [HttpPost("photos")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(200 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 200 * 1024 * 1024)]
    public async Task<IActionResult> SavePhotos(int id, string? go, int? photo)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null) return NotFound();
        var photos = (await _unitOfWork.Repository<ProductImage>().FindAsync(i => i.ProductId == id)).OrderBy(i => i.DisplayOrder).ThenBy(i => i.Id).ToList();
        var problems = new List<string>();

        if (Request.HasFormContentType && Request.Form.Files.Count > 0)
        {
            var folder = Path.Combine(_environment.WebRootPath, "img", "Products", id.ToString());
            Directory.CreateDirectory(folder);
            foreach (var file in Request.Form.Files.Where(f => f.Length > 0))
            {
                if (photos.Count >= ProductDraftService.MaxPhotos) { problems.Add(string.Format(_l["Draft_PhotoTooMany"], ProductDraftService.MaxPhotos)); break; }
                if (file.Length > ProductDraftService.MaxPhotoBytes) { problems.Add(string.Format(_l["Draft_PhotoTooBig"], file.FileName, ProductDraftService.MaxPhotoBytes / 1024 / 1024)); continue; }
                var name = $"{Guid.NewGuid():N}.jpg";
                var path = Path.Combine(folder, name);
                try
                {
                    await using var input = file.OpenReadStream();
                    ImageProcessing.ResizeToJpeg(input, path, 1600, 1600, 85, upscale: false);
                    var image = new ProductImage { ProductId = id, ImageUrl = $"/img/Products/{id}/{name}", AltText = product.Name };
                    await _unitOfWork.Repository<ProductImage>().AddAsync(image);
                    photos.Add(image);
                }
                catch (Exception ex)
                {
                    _logger.LogInformation(ex, "Product {ProductId}: {File} is not a readable picture", id, file.FileName);
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                    problems.Add(PhotoMessages.Unreadable(_l, file.FileName));
                }
            }
        }

        var target = photos.FirstOrDefault(p => p.Id == photo);
        if (target != null)
        {
            var index = photos.IndexOf(target);
            switch (go)
            {
                case "left" when index > 0:
                    (photos[index - 1], photos[index]) = (photos[index], photos[index - 1]);
                    break;
                case "right" when index < photos.Count - 1:
                    (photos[index + 1], photos[index]) = (photos[index], photos[index + 1]);
                    break;
                case "remove":
                    photos.Remove(target);
                    await _images.DeleteProductImageAsync(target.ImageUrl);
                    _unitOfWork.Repository<ProductImage>().Remove(target);
                    break;
            }
        }

        // The order on screen is the order in the shop; the first photo is the main one
        for (var i = 0; i < photos.Count; i++)
        {
            photos[i].DisplayOrder = i;
            photos[i].IsPrimary = i == 0;
        }
        await _unitOfWork.SaveChangesAsync();

        var origin = $"{Request.Scheme}://{Request.Host}";
        if (!origin.Contains("localhost", StringComparison.OrdinalIgnoreCase))
            await TryStripeAsync(product, () => new Stripe.ProductService().UpdateAsync(product.StripeProductId,
                new Stripe.ProductUpdateOptions { Images = photos.Take(8).Select(p => origin + p.ImageUrl).ToList() }));

        if (problems.Count > 0) TempData["EditError"] = string.Join(" ", problems);
        return problems.Count > 0 ? RedirectToAction(nameof(Index), new { id, section = "photos" }) : Saved(id, "photos");
    }

    // ---------- Barcodes per size and colour ----------
    [HttpPost("ean")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveEans(int id)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null) return NotFound();
        var variants = (await _unitOfWork.Repository<ProductVariant>().FindAsync(v => v.ProductId == id)).ToDictionary(v => v.Id);

        var typed = new Dictionary<int, string?>();
        foreach (var key in Request.Form.Keys.Where(k => k.StartsWith("Ean_")))
        {
            if (int.TryParse(key["Ean_".Length..], out var variantId) && variants.ContainsKey(variantId))
                typed[variantId] = Gtin.Clean(Request.Form[key]);
        }

        var errors = new Dictionary<string, string>();
        foreach (var (variantId, code) in typed.Where(t => t.Value != null))
        {
            if (!Gtin.IsValid(code))
                errors[$"Ean_{variantId}"] = _l[code!.Length is 8 or 12 or 13 or 14 && code.All(char.IsAsciiDigit) ? "AdminEan_CheckDigit" : "AdminEdit_EanInvalid"];
            else if (typed.Any(t => t.Key != variantId && t.Value == code))
                errors[$"Ean_{variantId}"] = _l["AdminEan_TwiceHere"];
        }

        // Elsewhere in the shop: another product's size and colour, or another product's pack code
        var codes = typed.Values.Where(c => c != null && Gtin.IsValid(c)).Select(c => c!).Distinct().ToList();
        if (codes.Count > 0)
        {
            var otherVariants = (await _unitOfWork.Repository<ProductVariant>().FindAsync(v => v.ProductId != id && v.EanCode != null && codes.Contains(v.EanCode))).ToList();
            var otherPacks = (await _unitOfWork.Products.FindAsync(p => p.Id != id && p.EanCode != null && codes.Contains(p.EanCode))).ToList();
            foreach (var (variantId, code) in typed.Where(t => t.Value != null && !errors.ContainsKey($"Ean_{t.Key}")))
            {
                if (otherVariants.Any(v => v.EanCode == code) || otherPacks.Any(p => p.EanCode == code))
                    errors[$"Ean_{variantId}"] = string.Format(_l["AdminEan_Taken"], code);
            }
        }

        if (errors.Count > 0)
        {
            var model = (await LoadAsync(id, "ean"))!;
            model.Errors = errors;
            model.EanInputs = typed;
            return View("Index", model);
        }

        foreach (var (variantId, code) in typed)
        {
            var variant = variants[variantId];
            if (variant.EanCode == code) continue;
            variant.EanCode = code;
            variant.UpdatedAt = DateTime.UtcNow;
        }
        await _unitOfWork.SaveChangesAsync();
        return Saved(id, "ean");
    }

    // ---------- Sizes and stock ----------
    [HttpPost("stock")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveStock(int id, List<int>? addSizes, List<int>? addColors)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null) return NotFound();
        var variants = (await _unitOfWork.Repository<ProductVariant>().FindAsync(v => v.ProductId == id)).ToList();

        foreach (var key in Request.Form.Keys.Where(k => k.StartsWith("Stock_")))
        {
            if (!int.TryParse(key["Stock_".Length..], out var variantId)) continue;
            var variant = variants.FirstOrDefault(v => v.Id == variantId);
            if (variant == null) continue;
            if (!int.TryParse(Request.Form[key], out var stock) || stock is < 0 or > MaxStock)
            {
                TempData["EditError"] = string.Format(_l["Draft_Error_Stock"], MaxStock);
                return RedirectToAction(nameof(Index), new { id, section = "stock" });
            }
            if (variant.StockQuantity != stock)
            {
                variant.StockQuantity = stock;
                variant.UpdatedAt = DateTime.UtcNow;
            }
        }

        // A new size or colour: one variant per new combination, with 0 in stock until the person types a number
        var sizeIds = variants.Where(v => v.SizeId.HasValue).Select(v => v.SizeId!.Value).Union(addSizes ?? new()).Distinct().ToList();
        var colorIds = variants.Where(v => v.ColorId.HasValue).Select(v => v.ColorId!.Value).Union(addColors ?? new()).Distinct().ToList();
        if ((addSizes?.Count ?? 0) + (addColors?.Count ?? 0) > 0)
        {
            var sizes = (await _unitOfWork.Sizes.FindAsync(s => sizeIds.Contains(s.Id))).ToDictionary(s => s.Id);
            var colors = (await _unitOfWork.Colors.FindAsync(c => colorIds.Contains(c.Id))).ToDictionary(c => c.Id);
            foreach (var colorId in colorIds.Where(colors.ContainsKey))
            foreach (var sizeId in sizeIds.Where(sizes.ContainsKey))
            {
                if (variants.Any(v => v.SizeId == sizeId && v.ColorId == colorId)) continue;
                var sizeCode = new string(sizes[sizeId].Name.Where(char.IsLetterOrDigit).Take(6).ToArray()).ToUpperInvariant();
                var colourCode = new string(colors[colorId].Name.Where(char.IsLetterOrDigit).Take(4).ToArray()).ToUpperInvariant();
                var variant = new ProductVariant
                {
                    ProductId = id,
                    SizeId = sizeId,
                    ColorId = colorId,
                    SKU = $"KK{id}-{sizeCode}{sizeId}-{colourCode}{colorId}",
                    Price = product.Price,
                    StockQuantity = 0,
                    StripePriceId = product.StripePriceId,
                    BusinessStripePriceId = product.BusinessStripePriceId,
                    IsActive = true
                };
                await _unitOfWork.Repository<ProductVariant>().AddAsync(variant);
                variants.Add(variant);
            }
            foreach (var sizeId in (addSizes ?? new()).Where(sizes.ContainsKey))
                if (!await _unitOfWork.Repository<ProductSize>().AnyAsync(ps => ps.ProductId == id && ps.SizeId == sizeId))
                    await _unitOfWork.Repository<ProductSize>().AddAsync(new ProductSize { ProductId = id, SizeId = sizeId });
            foreach (var colorId in (addColors ?? new()).Where(colors.ContainsKey))
                if (!await _unitOfWork.Repository<ProductColor>().AnyAsync(pc => pc.ProductId == id && pc.ColorId == colorId))
                    await _unitOfWork.Repository<ProductColor>().AddAsync(new ProductColor { ProductId = id, ColorId = colorId });
        }

        product.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Products.Update(product);
        await _unitOfWork.SaveChangesAsync();
        return Saved(id, "stock");
    }

    // ---------- Size guide ----------
    [HttpPost("sizeguide")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSizeGuide(int id, string? go, List<string>? columns, string? instructions, bool active = true)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null) return NotFound();
        var guide = await _unitOfWork.Repository<SizeGuide>().FirstOrDefaultAsync(g => g.ProductId == id);

        if (go == "remove")
        {
            if (guide != null)
            {
                _unitOfWork.Repository<SizeGuide>().Remove(guide);
                await _unitOfWork.SaveChangesAsync();
            }
            TempData["EditNotice"] = _l["AdminEdit_GuideRemoved"];
            return RedirectToAction(nameof(Index), new { id, section = "sizeguide" });
        }

        // Rows as the product page reads them: [["Rozmiar","Talia (cm)"],["S","64–68"]]
        var headers = (columns ?? new()).Take(MaxGuideColumns).Select(c => c?.Trim() ?? string.Empty).ToList();
        var used = Enumerable.Range(0, headers.Count).Where(i => i == 0 || !string.IsNullOrWhiteSpace(headers[i])).ToList();
        var table = new List<List<string>> { used.Select(i => i == 0 && string.IsNullOrWhiteSpace(headers[0]) ? _l["AdminEdit_GuideSize"] : headers[i]).ToList() };
        foreach (var key in Request.Form.Keys.Where(k => k.StartsWith("Row_")).OrderBy(k => k, StringComparer.Ordinal))
        {
            var cells = Request.Form[key].Select(v => v?.Trim() ?? string.Empty).ToList();
            var row = used.Select(i => i < cells.Count ? cells[i] : string.Empty).ToList();
            if (row.Skip(1).Any(c => c.Length > 0)) table.Add(row);
        }

        if (table.Count == 1 && string.IsNullOrWhiteSpace(instructions))
        {
            TempData["EditError"] = _l["AdminEdit_GuideEmpty"];
            return RedirectToAction(nameof(Index), new { id, section = "sizeguide" });
        }

        guide ??= new SizeGuide { ProductId = id };
        guide.SizeDataJson = table.Count > 1 ? JsonSerializer.Serialize(table) : null;
        guide.MeasurementInstructions = string.IsNullOrWhiteSpace(instructions) ? null : instructions.Trim();
        guide.IsActive = active;
        guide.UpdatedAt = DateTime.UtcNow;
        if (guide.Id == 0) await _unitOfWork.Repository<SizeGuide>().AddAsync(guide);
        else _unitOfWork.Repository<SizeGuide>().Update(guide);
        await _unitOfWork.SaveChangesAsync();
        return Saved(id, "sizeguide");
    }

    // ---------- helpers ----------

    private IActionResult Saved(int id, string section)
    {
        _work.Forget();
        TempData["EditNotice"] = _l["AdminEdit_Saved"];
        return RedirectToAction(nameof(Index), new { id, section });
    }

    private async Task TryStripeAsync(Product product, Func<Task> call)
    {
        if (string.IsNullOrEmpty(product.StripeProductId)) return;
        try { await call(); }
        catch (Exception ex)
        {
            // The shop is already up to date; Stripe's catalogue copy catches up on the next change or sync
            _logger.LogWarning(ex, "Stripe could not be updated for product {ProductId}", product.Id);
        }
    }

    private async Task UpsertTranslationAsync(List<ProductTranslation> translations, int productId, string culture, string name, string description)
    {
        var translation = translations.FirstOrDefault(t => t.CultureCode == culture);
        if (translation == null)
        {
            var slug = await Slugs.UniqueAsync(Slugs.From(name) is { Length: > 0 } s ? s : "produkt", async candidate =>
                await _unitOfWork.Repository<ProductTranslation>().AnyAsync(t => t.Slug == candidate) || await _unitOfWork.Products.AnyAsync(p => p.Slug == candidate));
            await _unitOfWork.Repository<ProductTranslation>().AddAsync(new ProductTranslation
                { ProductId = productId, CultureCode = culture, Name = name, Description = description, Slug = slug });
            return;
        }
        // The address stays as it is (links and search engines know it); only the words change
        translation.Name = name;
        translation.Description = description;
        translation.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Repository<ProductTranslation>().Update(translation);
    }

    private async Task<ProductEditViewModel?> LoadAsync(int id, string? section)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id, p => p.Images, p => p.Translations, p => p.Variants);
        if (product == null) return null;

        var options = new ProductDraftStepViewModel();
        await _drafts.FillOptionsAsync(options);
        var pl = product.Translations.FirstOrDefault(t => t.CultureCode == "pl-PL");
        var en = product.Translations.FirstOrDefault(t => t.CultureCode == "en-US");
        var photos = product.Images.OrderBy(i => i.DisplayOrder).ThenBy(i => i.Id).ToList();
        var sizeIds = product.Variants.Where(v => v.SizeId.HasValue).Select(v => v.SizeId!.Value).Distinct().ToList();
        var colorIds = product.Variants.Where(v => v.ColorId.HasValue).Select(v => v.ColorId!.Value).Distinct().ToList();
        var allSizes = (await _unitOfWork.Sizes.GetAllAsync()).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
        var allColors = (await _unitOfWork.Colors.GetAllAsync()).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Id).ToList();

        var model = new ProductEditViewModel
        {
            Section = ProductEditViewModel.Sections.Contains(section) ? section! : "details",
            Id = product.Id,
            Name = product.Name,
            Slug = pl?.Slug ?? product.Slug,
            IsActive = product.IsActive,
            PackSize = product.PackSize,
            MainPhoto = photos.Select(p => WebImages.Existing(_environment, p.ImageUrl)).FirstOrDefault(u => u != null),
            NamePl = pl?.Name ?? product.Name,
            DescriptionPl = pl?.Description ?? product.Description,
            NameEn = en?.Name,
            DescriptionEn = en?.Description,
            CategoryId = product.CategoryId,
            EanCode = product.EanCode,
            Categories = options.Categories,
            Price = product.Price,
            ForBusiness = product.IsAvailableForBusiness,
            BusinessPrice = product.BusinessPrice,
            MinBusinessQuantity = product.MinBusinessQuantity,
            BusinessOnly = product.IsBusinessOnly,
            VariantsWithOwnPrice = product.Variants.Count(v => v.Price != product.Price),
            PriceHistory = (await _unitOfWork.Repository<ProductPriceHistory>().FindAsync(h => h.ProductId == id)).OrderByDescending(h => h.ChangedAt).Take(10).ToList(),
            Photos = photos,
            Sizes = allSizes.Where(s => sizeIds.Contains(s.Id)).ToList(),
            Colors = allColors.Where(c => colorIds.Contains(c.Id)).ToList(),
            AllSizes = allSizes.Where(s => s.IsActive && !sizeIds.Contains(s.Id)).ToList(),
            AllColors = allColors.Where(c => c.IsActive && !colorIds.Contains(c.Id)).ToList(),
            Variants = product.Variants
                .GroupBy(v => ProductEditViewModel.Key(v.SizeId, v.ColorId))
                .ToDictionary(g => g.Key, g => g.First())
        };

        var guide = await _unitOfWork.Repository<SizeGuide>().FirstOrDefaultAsync(g => g.ProductId == id);
        model.HasSizeGuide = guide != null;
        model.SizeGuideActive = guide?.IsActive ?? true;
        model.GuideInstructions = guide?.MeasurementInstructions;
        var table = ProductPageService.ParseSizeTable(guide?.SizeDataJson);
        model.GuideColumns = table.FirstOrDefault() ?? new List<string> { _l["AdminEdit_GuideSize"], _l["AdminEdit_GuideWaist"], _l["AdminEdit_GuideHips"] };
        while (model.GuideColumns.Count < 4) model.GuideColumns.Add(string.Empty);
        foreach (var row in table.Skip(1).Where(r => r.Count > 0))
            model.GuideRows[row[0]] = row.Skip(1).ToList();

        if (product.ProductGroupId is int groupId)
        {
            model.Siblings = (await _unitOfWork.Products.FindAsync(p => p.ProductGroupId == groupId && p.Id != id))
                .OrderBy(p => p.PackSize)
                .Select(p => (p.Id, p.Name, p.PackSize, p.IsActive))
                .ToList();
        }

        // The stock section shows what changed lately and why (StockHistoryInterceptor writes it)
        if (model.Section == "stock")
        {
            var sizeNames = allSizes.ToDictionary(s => s.Id, s => s.Name);
            var colourNames = allColors.ToDictionary(c => c.Id, c => SwatchColours.LocalName(c, _l));
            var variants = product.Variants.ToDictionary(v => v.Id);
            string Label(int variantId) => variants.TryGetValue(variantId, out var v)
                ? string.Join(" · ", new[] { v.SizeId is int s ? sizeNames.GetValueOrDefault(s) : null, v.ColorId is int c ? colourNames.GetValueOrDefault(c) : null }
                    .Where(t => !string.IsNullOrEmpty(t)))
                : "—";
            model.StockHistory = (await _unitOfWork.Repository<StockChange>().Query().AsNoTracking()
                    .Where(c => c.ProductId == id)
                    .OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.Id)
                    .Take(30)
                    .ToListAsync())
                .Select(c => new StockHistoryRow(c.ChangedAt, Label(c.ProductVariantId), c.OldQuantity, c.NewQuantity, c.Source, c.Reference))
                .ToList();
        }
        return model;
    }

    // "9,95", "9.95" and "9" are all prices; anything else is no price
    private static decimal? ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalised = text.Trim().Replace(" ", "").Replace("zł", "", StringComparison.OrdinalIgnoreCase).Replace(',', '.');
        return decimal.TryParse(normalised, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? Math.Round(value, 2, MidpointRounding.AwayFromZero)
            : null;
    }
}
