using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Layout;

namespace Kokomija.Services
{
    /// <summary>
    /// Data for the storefront header, mobile drawer and footer. Scoped, so the header and the footer of
    /// one request share a single category query.
    /// </summary>
    public interface IStorefrontNavigationService
    {
        /// <summary>The top bar's categories: those the owner put there, in the places chosen in Menu i kategorie, at most <see cref="ShopMenu.TopBar"/>.</summary>
        Task<IReadOnlyList<NavCategoryViewModel>> GetCategoriesAsync();

        /// <summary>Every shown main category, in the panel's order: the home page, the shop page, the phone menu and the footer.</summary>
        Task<IReadOnlyList<NavCategoryViewModel>> GetAllCategoriesAsync();

        Task<FreeShippingOfferViewModel?> GetFreeShippingOfferAsync();
    }

    /// <summary>The shop's menu rules, shared by the shop and the panel.</summary>
    public static class ShopMenu
    {
        /// <summary>
        /// How many main categories fit the desktop bar, two on each side of the logo: more would push into the logo on a laptop.
        /// Every category is still on the home page, the shop page and the phone menu.
        /// </summary>
        public const int TopBar = 4;

        /// <summary>Whether a main category may be put in the top bar: it is there already, or the others leave room.</summary>
        public static bool HasRoom(bool alreadyThere, int othersThere) => alreadyThere || othersThere < TopBar;

        /// <summary>SiteSettings: the order of the top bar's places (Treści na stronie → Menu i kategorie), as category ids.</summary>
        public const string SettingsCategory = "Menu";
        public const string TopBarKey = "Menu.TopBar";

        /// <summary>
        /// The bar: the main categories put in it (ShowInNavbar), in the owner's places; one ticked on the Kategorie page since then
        /// comes after them, in the panel's order. At most <see cref="TopBar"/>.
        /// </summary>
        public static IReadOnlyList<T> Bar<T>(IEnumerable<T> shown, Func<T, int> id, Func<T, bool> inBar, IReadOnlyList<int> order) =>
            shown.Where(inBar)
                .Select((category, index) => (category, index))
                .OrderBy(c => Place(order, id(c.category)))
                .ThenBy(c => c.index)
                .Select(c => c.category)
                .Take(TopBar)
                .ToList();

        private static int Place(IReadOnlyList<int> order, int id)
        {
            for (var i = 0; i < order.Count; i++)
                if (order[i] == id) return i;
            return int.MaxValue;
        }

        public static IReadOnlyList<int> ParseIds(string? value) =>
            (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToList();

        public static string FormatIds(IEnumerable<int> ids) => string.Join(",", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }

    public class StorefrontNavigationService : IStorefrontNavigationService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<StorefrontNavigationService> _logger;
        private readonly ICatalogueCache _catalogue;
        private readonly IWebHostEnvironment _environment;
        private IReadOnlyList<NavCategoryViewModel>? _all;

        public StorefrontNavigationService(IUnitOfWork unitOfWork, ILogger<StorefrontNavigationService> logger, ICatalogueCache catalogue,
            IWebHostEnvironment environment)
        {
            _unitOfWork = unitOfWork;
            _logger = logger;
            _catalogue = catalogue;
            _environment = environment;
        }

        public async Task<IReadOnlyList<NavCategoryViewModel>> GetCategoriesAsync() =>
            ShopMenu.Bar(await GetAllCategoriesAsync(), c => c.Id, c => c.InTopBar, await TopBarOrderAsync());

        // The owner's places for the bar, kept with the catalogue's version (saving a site setting moves it on)
        private async Task<IReadOnlyList<int>> TopBarOrderAsync()
        {
            try
            {
                return await _catalogue.GetAsync<int[]>("nav:top-bar-order", async () =>
                {
                    var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == ShopMenu.SettingsCategory && s.Key == ShopMenu.TopBarKey))
                        .FirstOrDefault();
                    return ShopMenu.ParseIds(row?.Value).ToArray();
                });
            }
            catch (Exception ex)
            {
                // Without the order the bar still shows, in the panel's order
                _logger.LogError(ex, "Could not load the top bar's order");
                return Array.Empty<int>();
            }
        }

        public async Task<IReadOnlyList<NavCategoryViewModel>> GetAllCategoriesAsync()
        {
            if (_all != null)
            {
                return _all;
            }

            try
            {
                // The header, the footer and the home page read the menu on every page: kept with the catalogue's version
                var culture = CultureInfo.CurrentCulture.Name;
                _all = await _catalogue.GetAsync<IReadOnlyList<NavCategoryViewModel>>("nav:categories:" + culture,
                    async () => (await _unitOfWork.Categories.GetMenuCategoriesAsync())
                    .Select(c => new NavCategoryViewModel
                    {
                        Id = c.Id,
                        Name = Translate(c, culture),
                        Slug = c.Slug,
                        Description = TranslateDescription(c, culture),
                        ImageUrl = c.ImageUrl,
                        PhotoUrl = WebImages.Existing(_environment, c.ImageUrl),
                        InTopBar = c.ShowInNavbar,
                        IconCssClass = c.IconCssClass,
                        IconImagePath = c.IconImagePath,
                        Children = c.SubCategories
                            .Where(sc => sc.IsActive && sc.ShowInNavbar && !sc.IsDeleted)
                            .OrderBy(sc => sc.DisplayOrder)
                            .Select(sc => new NavCategoryViewModel
                            {
                                Id = sc.Id,
                                Name = Translate(sc, culture),
                                Slug = sc.Slug,
                                ImageUrl = sc.ImageUrl,
                                PhotoUrl = WebImages.Existing(_environment, sc.ImageUrl),
                                IconCssClass = sc.IconCssClass,
                                IconImagePath = sc.IconImagePath
                            })
                            .ToList()
                    })
                    .ToList());
            }
            catch (Exception ex)
            {
                // The header must render even if the database hiccups; the shop link still works.
                // (A failure is not kept: the next page asks again.)
                _logger.LogError(ex, "Could not load navbar categories");
                _all = Array.Empty<NavCategoryViewModel>();
            }

            return _all;
        }

        public async Task<FreeShippingOfferViewModel?> GetFreeShippingOfferAsync()
        {
            try
            {
                // Kept as a list of none or one, so "no offer" is kept too
                var offer = await _catalogue.GetAsync<IReadOnlyList<FreeShippingOfferViewModel>>("nav:free-shipping", async () =>
                {
                    var rates = await _unitOfWork.ShippingRates.FindAsync(r =>
                        r.IsActive && r.FreeShippingThreshold != null && (r.CountryCode == null || r.CountryCode == "PL"));
                    var cheapest = rates.OrderBy(r => r.FreeShippingThreshold).FirstOrDefault();
                    return cheapest == null
                        ? []
                        : [new FreeShippingOfferViewModel { Threshold = cheapest.FreeShippingThreshold!.Value, MethodName = cheapest.Name }];
                });
                return offer.FirstOrDefault();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load the free-shipping threshold");
                return null;
            }
        }

        private static string Translate(Category category, string culture)
        {
            var translation = FindTranslation(category, culture);
            return string.IsNullOrWhiteSpace(translation?.Name) ? category.Name : translation.Name;
        }

        private static string? TranslateDescription(Category category, string culture)
        {
            var translation = FindTranslation(category, culture);
            return string.IsNullOrWhiteSpace(translation?.Description) ? category.Description : translation.Description;
        }

        private static CategoryTranslation? FindTranslation(Category category, string culture) =>
            category.Translations?.FirstOrDefault(t => t.CultureCode == culture)
            ?? category.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL");
    }
}
