using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Security.Claims;

namespace Kokomija.Controllers;

[Authorize(Roles = StaffRoles.Shop)]
public class AdminProductController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<AdminProductController> _logger;
    private readonly IProductImageService _productImageService;
    private readonly ILocalizationService _localizationService;
    private readonly IStripeService _stripeService;
    private readonly IAutoTranslationService _autoTranslationService;
    private readonly IWebHostEnvironment _environment;
    private readonly IPromotionPrices _promotions;

    public AdminProductController(
        IUnitOfWork unitOfWork,
        ILogger<AdminProductController> logger,
        IProductImageService productImageService,
        ILocalizationService localizationService,
        IStripeService stripeService,
        IAutoTranslationService autoTranslationService,
        IWebHostEnvironment environment,
        IPromotionPrices promotions)
    {
        _environment = environment;
        _promotions = promotions;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _productImageService = productImageService;
        _localizationService = localizationService;
        _stripeService = stripeService;
        _autoTranslationService = autoTranslationService;
    }

    /// <summary>
    /// GET: Product Management page with search/filter support
    /// </summary>
    public async Task<IActionResult> Index(string? searchTerm = null, string? searchType = "all", bool? isBusinessOnly = null, int? categoryId = null, string? stock = null, string? visible = null, int page = 1, int pageSize = 25,
        [FromServices] IProductCodeFinder? codes = null)
    {
        _logger.LogInformation("Admin accessed product management. Search: {SearchTerm}, Type: {SearchType}, BusinessOnly: {BusinessOnly}", 
            searchTerm, searchType, isBusinessOnly);

        // A code that belongs to exactly one product (a scanner types the EAN and presses Enter, or a SKU or QR address is pasted)
        // opens that product straight away, found in the database without loading the catalogue
        if (codes != null && !string.IsNullOrWhiteSpace(searchTerm) && searchType is null or "all" or "ean" or "sku" && page <= 1)
        {
            var found = await codes.FindAsync(searchTerm, Request.Host.Host, take: 2);
            if (found.Products.Count == 1)
                return RedirectToAction("Index", "AdminProductEdit", new { id = found.Products[0].ProductId });
        }

        // One page, filtered, counted and paged in the database: the list reads 25 rows, not the catalogue
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        var result = await _unitOfWork.Products.AdminListAsync(new AdminProductFilter(
            searchTerm, searchType?.ToLowerInvariant(), isBusinessOnly, categoryId, stock is "out" or "low" ? stock : null,
            visible switch { "on" => true, "off" => false, _ => null }, page, pageSize, AdminWorkService.LowStockLimit));

        // "W promocji": what a running promotion makes cheaper now, with its percent (the rule the shop prices with)
        var promotions = await _promotions.SetAsync();
        var now = DateTime.UtcNow;
        Sale? SaleOf(AdminProductRow r) => promotions.SaleFor(r.Id, r.CategoryId, r.Price, now);

        var viewModel = new ProductManagementViewModel
        {
            Products = result.Rows.Select(r => new ProductListItemDto
            {
                Id = r.Id,
                SalePercent = SaleOf(r)?.Percent,
                SalePrice = SaleOf(r)?.Price,
                Name = r.Name,
                CategoryName = r.CategoryName,
                ParentCategoryName = r.ParentCategoryName,
                Price = r.Price,
                PackSize = r.PackSize,
                IsActive = r.IsActive,
                IsBusinessOnly = r.IsBusinessOnly,
                TotalStock = r.Stock,
                // Old rows hold relative paths that don't exist: those show the placeholder
                FeaturedImage = WebImages.Existing(_environment, r.Photo)
            }).ToList(),
            ActiveProducts = result.Shown,
            InactiveProducts = result.Hidden,
            // Keep search params for view
            SearchTerm = searchTerm,
            SearchType = searchType,
            IsBusinessOnly = isBusinessOnly,
            CategoryId = categoryId,
            Stock = stock is "out" or "low" ? stock : null,
            Visible = visible is "on" or "off" ? visible : null,
            DraftCount = await _unitOfWork.Repository<ProductDraft>().CountAsync(d => true),
            // Pagination
            CurrentPage = page,
            PageSize = pageSize,
            TotalPages = (int)Math.Ceiling(result.Total / (double)pageSize),
            TotalFilteredProducts = result.Total
        };

        // Load categories for filter dropdown
        var categories = await _unitOfWork.Categories.GetAllAsync();
        ViewBag.Categories = categories.Where(c => c.IsActive && !c.IsDeleted).OrderBy(c => c.DisplayOrder).ToList();

        ViewData["Title"] = "Product Management";
        return View(viewModel);
    }

    /// <summary>
    /// Export products to Excel with professional styling and detailed breakdown
    /// </summary>
    public async Task<IActionResult> ExportToExcel(string? searchTerm = null, string? searchType = "name", string? statusFilter = "all", bool? isBusinessOnly = null, int? categoryId = null)
    {
        // 1. Fetch filtered data (consistent with Index)
        var productsList = await _unitOfWork.Repository<Product>()
            .FindAsync(p => true, p => p.Category!.ParentCategory!);
        
        var productDtos = new List<ProductListItemDto>();
        
        // Fetch all price histories to calculate trends efficiently (avoid N+1)
        var allPriceHistories = await _unitOfWork.Repository<ProductPriceHistory>().GetAllAsync();
        var latestPriceHistories = allPriceHistories
            .GroupBy(h => h.ProductId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.ChangedAt).FirstOrDefault());

        foreach (var product in productsList)
        {
            var variants = (await _unitOfWork.Repository<ProductVariant>()
                .FindAsync(v => v.ProductId == product.Id)).ToList();
            
            productDtos.Add(new ProductListItemDto
            {
                Id = product.Id,
                Name = product.Name,
                CategoryName = product.Category?.Name,
                ParentCategoryName = product.Category?.ParentCategory?.Name,
                Price = product.Price,
                PackSize = product.PackSize,
                IsActive = product.IsActive,
                TotalStock = variants.Sum(v => v.StockQuantity),
                TotalVariants = variants.Count,
                CreatedAt = product.CreatedAt,
                UpdatedAt = product.UpdatedAt,
                StripeProductId = product.StripeProductId,
                IsBusinessOnly = product.IsBusinessOnly,
                BusinessPrice = product.BusinessPrice,
                IsAvailableForBusiness = product.IsAvailableForBusiness, // Ensure this property exists in DTO or map efficiently
                MinBusinessQuantity = product.MinBusinessQuantity,       // Ensure this property exists in DTO 
                SKUs = variants.Select(v => v.SKU).ToList(),
                VariantEans = variants.Where(v => v.EanCode != null).Select(v => v.EanCode!).ToList()
            });
        }

        // Apply filters
        var filteredProducts = productDtos.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var searchLower = searchTerm.ToLower().Trim();
            filteredProducts = searchType?.ToLower() switch
            {
                "sku" => filteredProducts.Where(p => p.SKUs.Any(s => s != null && s.ToLower().Contains(searchLower))),
                "stripe" => filteredProducts.Where(p => p.StripeProductId != null && p.StripeProductId.ToLower().Contains(searchLower)),
                "id" => filteredProducts.Where(p => p.Id.ToString() == searchTerm.Trim()),
                "name" => filteredProducts.Where(p => p.Name != null && p.Name.ToLower().Contains(searchLower)),
                "ean" => filteredProducts.Where(p => (p.EanCode != null && p.EanCode.ToLower().Contains(searchLower)) || p.VariantEans.Any(e => e.Contains(searchLower))),
                _ => filteredProducts.Where(p => 
                    (p.Name != null && p.Name.ToLower().Contains(searchLower)) ||
                    (p.StripeProductId != null && p.StripeProductId.ToLower().Contains(searchLower)) ||
                    p.SKUs.Any(s => s != null && s.ToLower().Contains(searchLower)) ||
                    (p.EanCode != null && p.EanCode.ToLower().Contains(searchLower)) ||
                    p.VariantEans.Any(e => e.Contains(searchLower))
                )
            };
        }

        if (isBusinessOnly.HasValue)
        {
            filteredProducts = filteredProducts.Where(p => p.IsBusinessOnly == isBusinessOnly.Value);
        }

        if (categoryId == Kokomija.Data.Abstract.AdminProductFilter.NoCategory)
        {
            filteredProducts = filteredProducts.Where(p => p.CategoryName == null);
        }
        else if (categoryId.HasValue)
        {
            var category = await _unitOfWork.Categories.GetByIdAsync(categoryId.Value);
            if (category != null)
            {
                filteredProducts = filteredProducts.Where(p => 
                    p.CategoryName == category.Name || p.ParentCategoryName == category.Name);
            }
        }
        
        // Status Filter
        if (!string.IsNullOrEmpty(statusFilter) && statusFilter != "all")
        {
            filteredProducts = statusFilter switch
            {
                "active" => filteredProducts.Where(p => p.IsActive),
                "inactive" => filteredProducts.Where(p => !p.IsActive),
                "low" => filteredProducts.Where(p => p.TotalStock > 0 && p.TotalStock < 20),
                "out" => filteredProducts.Where(p => p.TotalStock == 0),
                _ => filteredProducts
            };
        }

        var results = filteredProducts.OrderByDescending(p => p.CreatedAt).ToList();

        // 2. Generate Professional Excel
        using (var workbook = new ClosedXML.Excel.XLWorkbook())
        {
            // === SHEET 1: DASHBOARD ===
            var dashboardSheet = workbook.Worksheets.Add("Dashboard");
            
            // Title
            dashboardSheet.Cell(1, 1).Value = "KOKOMIJA INVENTORY DASHBOARD";
            dashboardSheet.Cell(1, 1).Style.Font.Bold = true;
            dashboardSheet.Cell(1, 1).Style.Font.FontSize = 20;
            dashboardSheet.Cell(1, 1).Style.Font.FontColor = ClosedXML.Excel.XLColor.DarkBlue;
            dashboardSheet.Cell(2, 1).Value = $"Generated: {DateTime.Now:dd MMM yyyy HH:mm}";

            // Metrics
            var totalProducts = results.Count;
            var activeProducts = results.Count(p => p.IsActive);
            var totalStock = results.Sum(p => p.TotalStock);
            var totalSellableValue = results.Sum(p => p.TotalStock * p.Price);
            var lowStockItems = results.Count(p => p.TotalStock > 0 && p.TotalStock < 10);
            var outOfStockItems = results.Count(p => p.TotalStock == 0);

            // KPI Cards implementation with cells
            int kpiRow = 4;
            
            // Total Market Value
            dashboardSheet.Cell(kpiRow, 1).Value = "Total Sellable Value";
            dashboardSheet.Cell(kpiRow, 1).Style.Font.Bold = true;
            dashboardSheet.Cell(kpiRow + 1, 1).Value = totalSellableValue;
            dashboardSheet.Cell(kpiRow + 1, 1).Style.NumberFormat.Format = "[$$-en-US]* #,##0.00";
            dashboardSheet.Cell(kpiRow + 1, 1).Style.Font.FontSize = 14;
            dashboardSheet.Cell(kpiRow + 1, 1).Style.Font.FontColor = ClosedXML.Excel.XLColor.Green;

            // Total Stock Count
            dashboardSheet.Cell(kpiRow, 3).Value = "Total Stock Units";
            dashboardSheet.Cell(kpiRow, 3).Style.Font.Bold = true;
            dashboardSheet.Cell(kpiRow + 1, 3).Value = totalStock;
            dashboardSheet.Cell(kpiRow + 1, 3).Style.Font.FontSize = 14;

            // Active Products
            dashboardSheet.Cell(kpiRow, 5).Value = "Active Products";
            dashboardSheet.Cell(kpiRow, 5).Style.Font.Bold = true;
            dashboardSheet.Cell(kpiRow + 1, 5).Value = $"{activeProducts} / {totalProducts}";
            dashboardSheet.Cell(kpiRow + 1, 5).Style.Font.FontSize = 14;

            // Inventory Alerts
            dashboardSheet.Cell(kpiRow, 7).Value = "Inventory Alerts";
            dashboardSheet.Cell(kpiRow, 7).Style.Font.Bold = true;
            dashboardSheet.Cell(kpiRow + 1, 7).Value = $"{outOfStockItems} OOS / {lowStockItems} Low";
            dashboardSheet.Cell(kpiRow + 1, 7).Style.Font.FontSize = 14;
            dashboardSheet.Cell(kpiRow + 1, 7).Style.Font.FontColor = ClosedXML.Excel.XLColor.Red;

            // Simple "Chart" - Inventory by Category
            int chartRow = 8;
            dashboardSheet.Cell(chartRow, 1).Value = "Inventory by Category";
            dashboardSheet.Cell(chartRow, 1).Style.Font.Bold = true;
            dashboardSheet.Cell(chartRow, 1).Style.Font.FontSize = 12;

            var categoryStats = results.GroupBy(p => p.CategoryName ?? "Uncategorized")
                .Select(g => new { Name = g.Key, Count = g.Count(), Stock = g.Sum(p => p.TotalStock) })
                .OrderByDescending(x => x.Stock)
                .ToList();

            int catRow = chartRow + 1;
            dashboardSheet.Cell(catRow, 1).Value = "Category";
            dashboardSheet.Cell(catRow, 2).Value = "Product Count";
            dashboardSheet.Cell(catRow, 3).Value = "Total Stock";
            dashboardSheet.Range(catRow, 1, catRow, 3).Style.Font.Bold = true;
            dashboardSheet.Range(catRow, 1, catRow, 3).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;

            catRow++;
            var maxStock = categoryStats.Any() ? categoryStats.Max(x => x.Stock) : 1;

            foreach (var stat in categoryStats)
            {
                dashboardSheet.Cell(catRow, 1).Value = stat.Name;
                dashboardSheet.Cell(catRow, 2).Value = stat.Count;
                dashboardSheet.Cell(catRow, 3).Value = stat.Stock;
                
                // Data Bar simulation
                if (stat.Stock > 0)
                {
                    // Visual placeholder if supported or just conditional formatting
                    // ClosedXML supports data bars on ranges
                }
                catRow++;
            }

            // Apply Data Bars to Stock column
            if (categoryStats.Any())
            {
                var stockRange = dashboardSheet.Range(chartRow + 2, 3, catRow - 1, 3);
                stockRange.AddConditionalFormat().DataBar(ClosedXML.Excel.XLColor.CornflowerBlue).LowestValue().HighestValue();
            }

            dashboardSheet.Columns().AdjustToContents();
            dashboardSheet.Column(1).Width = 30; // Category name width

            // === SHEET 2: PRODUCTS (Summary) ===
            var productsSheet = workbook.Worksheets.Add("Products");
            
            var productHeaders = new[] { 
                "ID", "Status", "Name", "Category", 
                "Pack Size", "Total Stock", "Retail Price", 
                "Total Value", "B2B Price", "Is B2B Only", "Created At"
            };

            int pRow = 1;
            for (int i = 0; i < productHeaders.Length; i++)
            {
                var cell = productsSheet.Cell(pRow, i + 1);
                cell.Value = productHeaders[i];
                cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.DarkSlateBlue;
                cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                cell.Style.Font.Bold = true;
            }

            pRow++;
            foreach (var item in results)
            {
                productsSheet.Cell(pRow, 1).Value = item.Id;
                productsSheet.Cell(pRow, 2).Value = item.IsActive ? "ACTIVE" : "INACTIVE";
                productsSheet.Cell(pRow, 2).Style.Font.FontColor = item.IsActive ? ClosedXML.Excel.XLColor.Green : ClosedXML.Excel.XLColor.Red;
                
                productsSheet.Cell(pRow, 3).Value = item.Name;
                productsSheet.Cell(pRow, 4).Value = item.CategoryName;
                productsSheet.Cell(pRow, 5).Value = item.PackSize;
                productsSheet.Cell(pRow, 6).Value = item.TotalStock;
                
                productsSheet.Cell(pRow, 7).Value = item.Price;
                productsSheet.Cell(pRow, 7).Style.NumberFormat.Format = "_-[$$-en-US]* #,##0.00_-";
                
                // Total Value (Stock * Price)
                productsSheet.Cell(pRow, 8).FormulaA1 = $"F{pRow}*G{pRow}"; 
                productsSheet.Cell(pRow, 8).Style.NumberFormat.Format = "_-[$$-en-US]* #,##0.00_-";

                productsSheet.Cell(pRow, 9).Value = item.BusinessPrice;
                productsSheet.Cell(pRow, 9).Style.NumberFormat.Format = "_-[$$-en-US]* #,##0.00_-";

                productsSheet.Cell(pRow, 10).Value = item.IsBusinessOnly ? "Yes" : "No";
                productsSheet.Cell(pRow, 11).Value = item.CreatedAt;

                pRow++;
            }
            productsSheet.Columns().AdjustToContents();
            productsSheet.SheetView.FreezeRows(1);

            // === SHEET 3: VARIANTS (Detailed SKUs) ===
            var variantsSheet = workbook.Worksheets.Add("Variants (SKUs)");
            
            var variantHeaders = new[] {
                "Product ID", "Product Name", "SKU", 
                "Size", "Color", "Pack Qty", "Stock Qty", "Variant Price", 
                "Status"
            };

            int vRow = 1;
            for (int i = 0; i < variantHeaders.Length; i++)
            {
                var cell = variantsSheet.Cell(vRow, i + 1);
                cell.Value = variantHeaders[i];
                cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.Teal;
                cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                cell.Style.Font.Bold = true;
            }
            
            vRow++;
            // Batch-fetch all variants with their related data for the filtered product IDs
            var exportProductIds = results.Select(r => r.Id).ToList();
            var exportVariants = (await _unitOfWork.Repository<ProductVariant>()
                .FindAsync(v => exportProductIds.Contains(v.ProductId), v => v.Size!, v => v.Color!, v => v.PackQuantity!)).ToList();
            var exportVariantsByProduct = exportVariants.GroupBy(v => v.ProductId)
                .ToDictionary(g => g.Key, g => g.ToList());
            
            foreach (var item in results)
            {
                var itemVariants = exportVariantsByProduct.GetValueOrDefault(item.Id, new List<ProductVariant>());
                foreach (var variant in itemVariants)
                {
                    variantsSheet.Cell(vRow, 1).Value = item.Id;
                    variantsSheet.Cell(vRow, 2).Value = item.Name;
                    variantsSheet.Cell(vRow, 3).Value = variant.SKU;
                    variantsSheet.Cell(vRow, 4).Value = variant.Size?.Name ?? "-";
                    variantsSheet.Cell(vRow, 5).Value = variant.Color?.Name ?? "-";
                    variantsSheet.Cell(vRow, 6).Value = variant.PackQuantity?.Name ?? "-";
                    variantsSheet.Cell(vRow, 7).Value = variant.StockQuantity;
                    
                    variantsSheet.Cell(vRow, 8).Value = variant.Price;
                    variantsSheet.Cell(vRow, 8).Style.NumberFormat.Format = "_-[$$-en-US]* #,##0.00_-";
                    
                    variantsSheet.Cell(vRow, 9).Value = variant.IsActive ? "Active" : "Inactive";
                    variantsSheet.Cell(vRow, 9).Style.Font.FontColor = variant.IsActive ? ClosedXML.Excel.XLColor.Green : ClosedXML.Excel.XLColor.Red;
                    
                    vRow++;
                }
            }
            variantsSheet.Columns().AdjustToContents();
            variantsSheet.SheetView.FreezeRows(1);

            using (var stream = new System.IO.MemoryStream())
            {
                workbook.SaveAs(stream);
                var content = stream.ToArray();
                return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Kokomija_Inventory_Report_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
            }
        }
    }


    /// <summary>
    /// API: Auto-translate product content from one language to another
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TranslateContent([FromBody] TranslateContentRequest request)
    {
        if (request == null)
            return Json(new { success = false, message = "Invalid request" });

        if (string.IsNullOrWhiteSpace(request.SourceLanguage) || string.IsNullOrWhiteSpace(request.TargetLanguage))
            return Json(new { success = false, message = "Source and target languages are required" });

        try
        {
            _logger.LogInformation("Auto-translating content from {Source} to {Target}", 
                request.SourceLanguage, request.TargetLanguage);

            var translations = new TranslateContentResponse();

            // Kick off all translation tasks in parallel
            var nameTask = !string.IsNullOrWhiteSpace(request.Name)
                ? _autoTranslationService.TranslateAsync(request.Name, request.SourceLanguage, request.TargetLanguage)
                : Task.FromResult<Kokomija.Services.TranslationResult>(null!);
            var descTask = !string.IsNullOrWhiteSpace(request.Description)
                ? _autoTranslationService.TranslateAsync(request.Description, request.SourceLanguage, request.TargetLanguage)
                : Task.FromResult<Kokomija.Services.TranslationResult>(null!);
            var metaTask = !string.IsNullOrWhiteSpace(request.MetaDescription)
                ? _autoTranslationService.TranslateAsync(request.MetaDescription, request.SourceLanguage, request.TargetLanguage)
                : Task.FromResult<Kokomija.Services.TranslationResult>(null!);
            var keywordsTask = !string.IsNullOrWhiteSpace(request.MetaKeywords)
                ? _autoTranslationService.TranslateAsync(request.MetaKeywords, request.SourceLanguage, request.TargetLanguage)
                : Task.FromResult<Kokomija.Services.TranslationResult>(null!);

            await Task.WhenAll(nameTask, descTask, metaTask, keywordsTask);

            var nameResult = await nameTask;
            if (nameResult != null) translations.Name = nameResult.TranslatedText;

            var descResult = await descTask;
            if (descResult != null) translations.Description = descResult.TranslatedText;

            var metaResult = await metaTask;
            if (metaResult != null) translations.MetaDescription = metaResult.TranslatedText;

            var keywordsResult = await keywordsTask;
            if (keywordsResult != null) translations.MetaKeywords = keywordsResult.TranslatedText;

            // Generate slug from translated name if not provided
            if (!string.IsNullOrWhiteSpace(translations.Name))
            {
                translations.Slug = GenerateSlug(translations.Name);
            }

            return Json(new { 
                success = true, 
                translations,
                message = "Translation completed successfully"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during auto-translation");
            return Json(new { success = false, message = "Translation failed. Please try again or enter manually." });
        }
    }

    /// <summary>
    /// Generate URL-friendly slug from text
    /// </summary>
    private static string GenerateSlug(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        // Convert to lowercase
        var slug = text.ToLowerInvariant();

        // Replace Polish characters
        var polishChars = new Dictionary<char, string>
        {
            {'ą', "a"}, {'ć', "c"}, {'ę', "e"}, {'ł', "l"}, {'ń', "n"},
            {'ó', "o"}, {'ś', "s"}, {'ź', "z"}, {'ż', "z"},
            {'Ą', "a"}, {'Ć', "c"}, {'Ę', "e"}, {'Ł', "l"}, {'Ń', "n"},
            {'Ó', "o"}, {'Ś', "s"}, {'Ź', "z"}, {'Ż', "z"}
        };

        foreach (var kvp in polishChars)
        {
            slug = slug.Replace(kvp.Key.ToString(), kvp.Value);
        }

        // Replace spaces and special characters with hyphens
        slug = System.Text.RegularExpressions.Regex.Replace(slug, @"[^a-z0-9]+", "-");

        // Remove leading/trailing hyphens
        slug = slug.Trim('-');

        return slug;
    }

    // The old single-page form and the 3,600-line wizard are replaced by "Add a product" in short steps with
    // drafts (AdminNewProductController); old links and bookmarks land there
    [HttpGet]
    public IActionResult Create() => RedirectToAction("Index", "AdminNewProduct");

    [HttpGet("AdminProduct/CreateWizard")]
    public IActionResult CreateWizard() => RedirectToAction("Index", "AdminNewProduct");

    // Changing a product moved to AdminProductEditController (one task per screen, AdminProduct/Edit/{id}/{section})

    /// <summary>
    /// POST: delete a product. One that was ever ordered is hidden instead (orders keep pointing at it); one that
    /// never sold is removed with its photos, carts and wishlists, and its Stripe product. Form or script, see Answer.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var product = await _unitOfWork.Products.GetProductWithDetailsAsync(id);
        if (product == null)
            return Answer(false, _localizationService["AdminProducts_NotFound"]);

        try
        {
            var variantIds = (await _unitOfWork.Repository<ProductVariant>().FindAsync(v => v.ProductId == id)).Select(v => v.Id).ToList();
            var hasSales = await _unitOfWork.Repository<OrderItem>().AnyAsync(oi => variantIds.Contains(oi.ProductVariantId));

            if (hasSales)
            {
                product.IsActive = false;
                product.UpdatedAt = DateTime.UtcNow;
                _unitOfWork.Products.Update(product);
                await _unitOfWork.SaveChangesAsync();
                if (!string.IsNullOrEmpty(product.StripeProductId))
                {
                    try { await _stripeService.ArchiveStripeProductAsync(product.StripeProductId); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Stripe product {StripeProductId} could not be archived", product.StripeProductId); }
                }
                return Answer(true, string.Format(_localizationService["AdminProducts_HiddenBecauseSold"], product.Name));
            }

            if (!string.IsNullOrEmpty(product.StripeProductId))
            {
                // A Stripe product with prices can't be deleted, only archived: archive it if deleting fails
                try { await _stripeService.DeleteStripeProductAsync(product.StripeProductId); }
                catch
                {
                    try { await _stripeService.ArchiveStripeProductAsync(product.StripeProductId); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Stripe product {StripeProductId} could not be archived", product.StripeProductId); }
                }
            }

            _unitOfWork.Repository<Cart>().RemoveRange(await _unitOfWork.Repository<Cart>().FindAsync(c => c.ProductId == product.Id));
            _unitOfWork.Repository<Wishlist>().RemoveRange(await _unitOfWork.Repository<Wishlist>().FindAsync(w => w.ProductId == product.Id));
            foreach (var image in product.Images)
                await _productImageService.DeleteProductImageAsync(image.ImageUrl);

            var name = product.Name;
            var groupId = product.ProductGroupId;
            _unitOfWork.Products.Remove(product);
            await _unitOfWork.SaveChangesAsync();

            // The last pack of a family takes the family with it; the photo folder goes when it is empty
            if (groupId is int group && !await _unitOfWork.Products.AnyAsync(p => p.ProductGroupId == group))
            {
                var empty = await _unitOfWork.Repository<ProductGroup>().GetByIdAsync(group);
                if (empty != null)
                {
                    _unitOfWork.Repository<ProductGroup>().Remove(empty);
                    await _unitOfWork.SaveChangesAsync();
                }
            }
            try
            {
                var folder = Path.Combine(_environment.WebRootPath, "img", "Products", id.ToString());
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (IOException) { /* a leftover empty folder does no harm */ }

            return Answer(true, string.Format(_localizationService["AdminProducts_Deleted"], name));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Product {ProductId} could not be deleted", id);
            return Answer(false, _localizationService["AdminProducts_SaveFailed"]);
        }
    }

    /// <summary>
    /// POST: show or hide a product in the shop. Hidden products leave the shoppers' carts (checkout refuses them
    /// anyway) and their Stripe product is switched off; prices stay (checkout sends its own amounts).
    /// Answers a form with a redirect and a message, a script with JSON.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive([FromForm] int id)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product == null)
            return Answer(false, _localizationService["AdminProducts_NotFound"]);

        try
        {
            product.IsActive = !product.IsActive;
            product.UpdatedAt = DateTime.UtcNow;
            _unitOfWork.Products.Update(product);

            if (!product.IsActive)
            {
                var cartLines = await _unitOfWork.Repository<Cart>().FindAsync(c => c.ProductId == product.Id);
                _unitOfWork.Repository<Cart>().RemoveRange(cartLines);
            }
            await _unitOfWork.SaveChangesAsync();

            if (!string.IsNullOrEmpty(product.StripeProductId))
            {
                try
                {
                    await new Stripe.ProductService().UpdateAsync(product.StripeProductId, new Stripe.ProductUpdateOptions { Active = product.IsActive });
                }
                catch (Stripe.StripeException ex)
                {
                    // The shop already shows or hides it; Stripe's catalogue is only a copy
                    _logger.LogWarning(ex, "Stripe product {StripeProductId} could not be switched", product.StripeProductId);
                }
            }

            return Answer(true, string.Format(_localizationService[product.IsActive ? "AdminProducts_Shown_Done" : "AdminProducts_Hidden"], product.Name));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Product {ProductId} could not be shown or hidden", id);
            return Answer(false, _localizationService["AdminProducts_SaveFailed"]);
        }
    }

    // A form gets a redirect with the message; a script (fetch / jQuery) gets JSON
    private IActionResult Answer(bool success, string message)
    {
        HttpContext.RequestServices.GetRequiredService<IAdminWorkService>().Forget();
        if (Request.Headers.XRequestedWith == "XMLHttpRequest" || Request.Headers.Accept.ToString().Contains("application/json"))
            return Json(new { success, message });
        TempData[success ? "ProductsNotice" : "ProductsError"] = message;
        var back = Request.Headers.Referer.ToString();
        return Url.IsLocalUrl(back) || (Uri.TryCreate(back, UriKind.Absolute, out var uri) && uri.Host == Request.Host.Host)
            ? Redirect(back)
            : RedirectToAction(nameof(Index));
    }

}

public class ProductCouponCreateDto
{
    public int ProductId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DiscountType { get; set; } = "percentage";
    public decimal DiscountValue { get; set; }
    public DateTime? ValidUntil { get; set; }
    public int? UsageLimit { get; set; }
}

public class ProductCouponUpdateDto
{
    public int Id { get; set; }
    public string? Description { get; set; }
    public DateTime? ValidUntil { get; set; }
    public int? UsageLimit { get; set; }
    public int? UsageLimitPerUser { get; set; }
    public decimal? MinimumOrderAmount { get; set; }
    public decimal? MaximumDiscountAmount { get; set; }
    public bool IsActive { get; set; } = true;
}
