namespace Kokomija.Models.ViewModels.Layout
{
    /// <summary>A category as the header, drawer and footer show it: already translated.</summary>
    public class NavCategoryViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string? Description { get; set; }
        /// <summary>Category photo as stored by the admin (may point at a missing file).</summary>
        public string? ImageUrl { get; set; }
        /// <summary>The photo only when its file is there: what pages show.</summary>
        public string? PhotoUrl { get; set; }
        /// <summary>The owner put it in the top bar (ShowInNavbar); the bar shows the first <see cref="Kokomija.Services.ShopMenu.TopBar"/>.</summary>
        public bool InTopBar { get; set; }
        public string? IconCssClass { get; set; }
        public string? IconImagePath { get; set; }
        public IReadOnlyList<NavCategoryViewModel> Children { get; set; } = Array.Empty<NavCategoryViewModel>();
    }

    /// <summary>The cheapest free-shipping offer among the active Polish shipping rates.</summary>
    public class FreeShippingOfferViewModel
    {
        public decimal Threshold { get; set; }
        public string MethodName { get; set; } = string.Empty;
    }

    public class SiteHeaderViewModel
    {
        /// <summary>The top bar's categories (at most <see cref="Kokomija.Services.ShopMenu.TopBar"/>).</summary>
        public IReadOnlyList<NavCategoryViewModel> Categories { get; set; } = Array.Empty<NavCategoryViewModel>();

        /// <summary>Every shown category, for the phone menu: it has room for all of them.</summary>
        public IReadOnlyList<NavCategoryViewModel> AllCategories { get; set; } = Array.Empty<NavCategoryViewModel>();

        /// <summary>Categories shown left of the logo (the first half, rounded up).</summary>
        public IReadOnlyList<NavCategoryViewModel> LeftCategories =>
            Categories.Take((Categories.Count + 1) / 2).ToList();

        /// <summary>Categories shown right of the logo.</summary>
        public IReadOnlyList<NavCategoryViewModel> RightCategories =>
            Categories.Skip((Categories.Count + 1) / 2).ToList();

        public FreeShippingOfferViewModel? FreeShipping { get; set; }

        /// <summary>A promotion runs now: the bar and the drawer link to the Promocje page.</summary>
        public bool SaleRunning { get; set; }

        /// <summary>The Promocje page is the one shown.</summary>
        public bool OnSalePage { get; set; }

        /// <summary>Slug of the category page being viewed, for aria-current.</summary>
        public string? ActiveSlug { get; set; }
    }

    public class SiteFooterViewModel
    {
        public Kokomija.Services.CompanyProfile Company { get; set; } = new();
        public IReadOnlyList<NavCategoryViewModel> Categories { get; set; } = Array.Empty<NavCategoryViewModel>();
    }
}
