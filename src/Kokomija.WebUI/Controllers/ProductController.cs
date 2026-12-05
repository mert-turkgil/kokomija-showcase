using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Listing;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Kokomija.Controllers
{
    /// <summary>
    /// Example controller demonstrating Unit of Work pattern usage
    /// This serves as a reference for how to use the data layer
    /// </summary>
    public class ProductController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<ProductController> _logger;
        private readonly Kokomija.Services.ILocalizationService _localizationService;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly INIPValidationService _nipValidationService;
        private readonly IProductPageService _productPage;
        private readonly IProductListingService _listing;
        private readonly IProductCardService _cards;
        private readonly IPromotionPrices _promotions;

        public ProductController(
            IUnitOfWork unitOfWork, 
            ILogger<ProductController> logger,
            Kokomija.Services.ILocalizationService localizationService,
            UserManager<ApplicationUser> userManager,
            INIPValidationService nipValidationService,
            IProductPageService productPage,
            IProductListingService listing,
            IProductCardService cards,
            IPromotionPrices promotions)
        {
            _cards = cards;
            _promotions = promotions;
            _unitOfWork = unitOfWork;
            _logger = logger;
            _localizationService = localizationService;
            _userManager = userManager;
            _nipValidationService = nipValidationService;
            _productPage = productPage;
            _listing = listing;
        }

        #region Helper Methods

        /// <summary>
        /// Checks if the current user is in business mode
        /// </summary>
        private async Task<bool> IsBusinessModeActiveAsync()
        {
            if (!User.Identity?.IsAuthenticated == true)
                return false;

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return false;

            var profile = await _nipValidationService.GetBusinessProfileAsync(user.Id);
            return profile?.IsBusinessModeActive == true && profile?.IsVerified == true;
        }

        #endregion

        // GET: Product (/pl/produkty, /en/products)
        public Task<IActionResult> Index([FromQuery] ProductListingQuery query) =>
            ListingAsync(ListingKind.All, null, null, query);

        // GET: /pl/promocje, /en/sale: everything a running promotion makes cheaper (empty, and saying so, when none runs)
        public Task<IActionResult> Sale([FromQuery] ProductListingQuery query) =>
            ListingAsync(ListingKind.Sale, null, null, query);


        // GET: /pl/produkt/nazwa-produktu or /en/product/product-name
        // SEO-friendly product URL by localized slug
        [Route("{culture}/produkt/{slug}")]
        [Route("{culture}/product/{slug}")]
        public async Task<IActionResult> DetailsBySlug(string culture, string slug)
        {
            try
            {
                // The language comes from the /pl/ or /en/ prefix (UrlCultureProvider)

                // Get product by slug (searches all language slugs)
                var product = await _unitOfWork.Products.GetProductBySlugAsync(slug, culture);

                // Handle product not found
                if (product == null)
                {
                    _logger.LogWarning("Product not found for slug: {Slug}, culture: {Culture}", slug, culture);
                    return ProductNotFound();
                }

                // Get the correct translation for this culture
                var translation = product.Translations.FirstOrDefault(t => t.CultureCode.StartsWith(culture));
                
                // Canonical URL redirect: if the slug doesn't match the current culture's slug, redirect
                if (translation != null && !string.IsNullOrEmpty(translation.Slug))
                {
                    var normalizedInputSlug = NormalizeSlugForComparison(slug);
                    var normalizedTranslationSlug = translation.Slug.ToLowerInvariant();
                    
                    if (normalizedInputSlug != normalizedTranslationSlug)
                    {
                        // Redirect to the canonical URL with the correct slug for this culture
                        var routeName = culture == "pl" ? "produkt" : "product";
                        var canonicalUrl = $"/{culture}/{routeName}/{translation.Slug}";
                        _logger.LogInformation("Redirecting from {OldSlug} to canonical URL: {CanonicalUrl}", slug, canonicalUrl);
                        return RedirectPermanent(canonicalUrl);
                    }
                }

                // Handle inactive/archived/deleted products
                if (!product.IsActive)
                {
                    _logger.LogInformation("Product is inactive: {Slug}, culture: {Culture}", slug, culture);
                    
                    // Check if there are similar active products in the same group
                    if (product.ProductGroupId.HasValue)
                    {
                        var alternativeProducts = await _unitOfWork.Products.FindAsync(p => 
                            p.ProductGroupId == product.ProductGroupId && 
                            p.IsActive && 
                            p.Id != product.Id);
                        
                        if (alternativeProducts.Any())
                        {
                            ViewData["AlternativeProducts"] = alternativeProducts.ToList();
                        }
                    }
                    
                    // Check if there are similar products in the same category
                    else if (product.CategoryId.HasValue)
                    {
                        var categoryProducts = await _unitOfWork.Products.GetProductsByCategoryAsync(product.CategoryId.Value);
                        var alternatives = categoryProducts.Where(p => p.Id != product.Id && p.IsActive).Take(4).ToList();
                        if (alternatives.Any())
                        {
                            ViewData["AlternativeProducts"] = alternatives;
                        }
                    }

                    ViewData["ProductName"] = product.Name;
                    ViewData["CurrentCulture"] = culture;
                    // The friendly page stays for people; the 404 takes a hidden product out of search results
                    Response.StatusCode = StatusCodes.Status404NotFound;
                    return View("ProductUnavailable");
                }

                // Check stock availability
                var hasStock = product.Variants?.Any(v => v.StockQuantity > 0) ?? true;
                ViewData["HasStock"] = hasStock;

                // Check if user is in business mode for B2B pricing
                var isBusinessMode = await IsBusinessModeActiveAsync();
                ViewData["IsBusinessMode"] = isBusinessMode;
                
                // Check if this is a business-only product and user doesn't have business access
                if (product.IsBusinessOnly && !isBusinessMode)
                {
                    _logger.LogInformation("Product {ProductId} is business-only, user not in business mode", product.Id);
                    ViewData["ProductName"] = product.Name;
                    ViewData["Robots"] = "noindex, follow";
                    return View("ProductBusinessOnly");
                }

                // Wholesale-only goods are for verified companies, not for search results
                if (product.IsBusinessOnly)
                    ViewData["Robots"] = "noindex, follow";

                return View("Details", await _productPage.BuildAsync(product, culture));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving product details for slug: {Slug}, culture: {Culture}", slug, culture);
                Response.StatusCode = StatusCodes.Status500InternalServerError;
                return View("Error");
            }
        }

        // A page for people, and the truth for search engines: an address with no product answers 404, so it leaves the index
        private ViewResult ProductNotFound()
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return View("ProductNotFound");
        }

        // GET: Product/Details/5 - old id links go to the product's own URL (one page, one code path)
        public async Task<IActionResult> Details(int id)
        {
            var product = await _unitOfWork.Products.GetByIdAsync(id, p => p.Translations);
            var culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? "pl" : "en";
            var slug = product?.Translations.FirstOrDefault(t => t.CultureCode.StartsWith(culture))?.Slug ?? product?.Slug;
            if (string.IsNullOrEmpty(slug))
            {
                return ProductNotFound();
            }
            return RedirectPermanent($"/{culture}/{(culture == "pl" ? "produkt" : "product")}/{slug}");
        }

        // GET: /pl/kategoria/damskie, /en/category/damskie. The old /Product/Category?slug=damskie (links already shared,
        // printed codes) moves there for good, with its filters.
        public async Task<IActionResult> Category(string slug, [FromQuery] ProductListingQuery query, [FromServices] ILocalizedUrlService urls)
        {
            var inPath = RouteData.Values.ContainsKey("culture");
            if (!inPath && !string.IsNullOrWhiteSpace(slug) && HttpMethods.IsGet(Request.Method))
            {
                var rest = Request.Query.Where(p => !string.Equals(p.Key, "slug", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(p => p.Value.Select(v => new KeyValuePair<string, string?>(p.Key, v)));
                return RedirectPermanent(urls.GetCategoryUrl(slug) + QueryString.Create(rest));
            }
            return await ListingAsync(ListingKind.Category, slug, null, query, inPath);
        }

        // GET: Product/Search?q=majtki
        public async Task<IActionResult> Search(string q, [FromQuery] ProductListingQuery query)
        {
            if (string.IsNullOrWhiteSpace(q))
                return RedirectToAction(nameof(Index));
            return await ListingAsync(ListingKind.Search, null, q, query);
        }

        // One listing for all three: the page, or (for js/listing.js) just the part that changes: the filters and
        // results ("results") or the next page of cards ("items")
        private async Task<IActionResult> ListingAsync(ListingKind kind, string? slug, string? q, ProductListingQuery query, bool categoryInPath = false)
        {
            var model = await _listing.BuildAsync(kind, slug, q, query);
            if (model == null)
                return NotFound();
            model.CategoryInPath = categoryInPath;

            // "Show more" renders only the next page of cards; whatever is rendered is loaded in one go
            var partial = Request.Query["partial"].ToString();
            if (partial == "items")
                model.FirstIndex = (model.Query.Page - 1) * ProductListingService.PageSize;
            await _cards.PrefetchAsync(model.ProductIds.Skip(model.FirstIndex));

            return partial switch
            {
                "results" => PartialView("_ListingBody", model),
                "items" => PartialView("_ListingItems", model),
                _ => View("Index", model),
            };
        }

        // API: Get specific color by ID
        [HttpGet("api/colors/{id}")]
        public async Task<IActionResult> GetColor(int id)
        {
            try
            {
                var color = await _unitOfWork.Colors.GetByIdAsync(id);
                if (color == null)
                    return NotFound();

                return Json(new { id = color.Id, name = color.DisplayName ?? color.Name, hexCode = color.HexCode });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving color {ColorId}", id);
                return BadRequest();
            }
        }

        // API: Get specific size by ID
        [HttpGet("api/sizes/{id}")]
        public async Task<IActionResult> GetSize(int id)
        {
            try
            {
                var size = await _unitOfWork.Sizes.GetByIdAsync(id);
                if (size == null)
                    return NotFound();

                return Json(new { id = size.Id, name = size.DisplayName });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving size {SizeId}", id);
                return BadRequest();
            }
        }

        // API: Get product by ID with details
        [HttpGet("api/products/{id}")]
        public async Task<IActionResult> GetProductApi(int id)
        {
            try
            {
                var product = await _unitOfWork.Products.GetProductWithDetailsAsync(id);
                if (product == null || !product.IsActive || (product.IsBusinessOnly && !await IsBusinessModeActiveAsync()))
                    return NotFound();

                return Json(new
                {
                    id = product.Id,
                    name = product.Name,
                    // The mini-cart's price: a running promotion's counts
                    price = await _promotions.SaleAsync(product.Id, product.CategoryId, product.Price) is { } sale ? sale.Price : product.Price,
                    images = product.Images?.Select(img => new { imageUrl = img.ImageUrl }).ToList()
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving product {ProductId}", id);
                return BadRequest();
            }
        }

        // Helper method to load related products for a product
        // Helper method to generate localized product URL
        public static string GetLocalizedProductUrl(Kokomija.Entity.Product product, string culture)
        {
            // Find translation for the culture
            var translation = product.Translations?.FirstOrDefault(t => t.CultureCode.StartsWith(culture));
            var slug = translation?.Slug ?? product.Slug ?? product.Id.ToString();

            // Get the localized path segment
            var productPath = culture switch
            {
                "pl" => "produkt",
                _ => "product"
            };

            return $"/{culture}/{productPath}/{slug}";
        }
        
        /// <summary>
        /// Normalizes a slug for comparison - converts Polish characters to ASCII and handles multiple dashes
        /// </summary>
        private static string NormalizeSlugForComparison(string slug)
        {
            if (string.IsNullOrEmpty(slug))
                return slug;
            
            // URL decode first
            slug = System.Net.WebUtility.UrlDecode(slug);
            
            // Convert to lowercase
            slug = slug.ToLowerInvariant();
            
            // Polish character mappings
            var polishMappings = new Dictionary<char, char>
            {
                {'ą', 'a'}, {'ć', 'c'}, {'ę', 'e'}, {'ł', 'l'}, {'ń', 'n'},
                {'ó', 'o'}, {'ś', 's'}, {'ź', 'z'}, {'ż', 'z'},
                {'Ą', 'a'}, {'Ć', 'c'}, {'Ę', 'e'}, {'Ł', 'l'}, {'Ń', 'n'},
                {'Ó', 'o'}, {'Ś', 's'}, {'Ź', 'z'}, {'Ż', 'z'}
            };
            
            var result = new System.Text.StringBuilder();
            foreach (var c in slug)
            {
                if (polishMappings.TryGetValue(c, out var replacement))
                    result.Append(replacement);
                else
                    result.Append(c);
            }
            
            slug = result.ToString();
            
            // Replace multiple consecutive dashes with single dash
            while (slug.Contains("--"))
            {
                slug = slug.Replace("--", "-");
            }
            
            // Trim dashes from start and end
            slug = slug.Trim('-');
            
            return slug;
        }
    }
}
