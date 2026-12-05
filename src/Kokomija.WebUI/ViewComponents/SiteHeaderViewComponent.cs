using Kokomija.Models.ViewModels.Layout;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>Storefront header: utility bar, category bar with the centred logo, and the mobile drawer.</summary>
    public class SiteHeaderViewComponent : ViewComponent
    {
        private readonly IStorefrontNavigationService _navigation;
        private readonly IPromotionPrices _promotions;

        public SiteHeaderViewComponent(IStorefrontNavigationService navigation, IPromotionPrices promotions)
        {
            _navigation = navigation;
            _promotions = promotions;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var isCategoryPage = string.Equals(RouteData.Values["controller"] as string, "Product", StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(RouteData.Values["action"] as string, "Category", StringComparison.OrdinalIgnoreCase);

            var now = DateTime.UtcNow;
            var model = new SiteHeaderViewModel
            {
                SaleRunning = (await _promotions.SetAsync()).All.Any(p => p.RunsAt(now)),
                OnSalePage = string.Equals(RouteData.Values["controller"] as string, "Product", StringComparison.OrdinalIgnoreCase)
                             && string.Equals(RouteData.Values["action"] as string, "Sale", StringComparison.OrdinalIgnoreCase),
                Categories = await _navigation.GetCategoriesAsync(),
                AllCategories = await _navigation.GetAllCategoriesAsync(),
                FreeShipping = await _navigation.GetFreeShippingOfferAsync(),
                // The slug is in the address (/pl/kategoria/{slug}); an old link still carries it in the query string
                ActiveSlug = isCategoryPage
                    ? RouteData.Values["slug"] as string ?? HttpContext.Request.Query["slug"].FirstOrDefault()
                    : null
            };

            return View(model);
        }
    }
}
