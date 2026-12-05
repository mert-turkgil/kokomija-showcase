using Kokomija.Models.ViewModels.Layout;

namespace Kokomija.Models.ViewModels
{
    public class HomeIndexViewModel
    {
        /// <summary>The two departments shown as full-height doors (the first two navbar categories).</summary>
        public IReadOnlyList<HomeDoorViewModel> Doors { get; set; } = Array.Empty<HomeDoorViewModel>();

        /// <summary>The remaining navbar categories, listed in the band under the doors.</summary>
        public IReadOnlyList<NavCategoryViewModel> MoreCategories { get; set; } = Array.Empty<NavCategoryViewModel>();

        /// <summary>
        /// The "Kategorie" shelf: the owner's places (Menu i kategorie), each card's photo its favourite product's; until saved, every
        /// shown main category. Empty when the owner emptied it: the section is left out.
        /// </summary>
        public IReadOnlyList<NavCategoryViewModel> Categories { get; set; } = Array.Empty<NavCategoryViewModel>();

        public FreeShippingOfferViewModel? FreeShipping { get; set; }

        /// <summary>Newest active products; each card loads its own details (ProductCard view component).</summary>
        public IReadOnlyList<int> NewProductIds { get; set; } = Array.Empty<int>();

        /// <summary>The coupon worth showing to this visitor, if any.</summary>
        public CouponBannerViewModel? Coupon { get; set; }

        /// <summary>Invite to the B2B mode, unless the visitor already has a verified business profile.</summary>
        public bool ShowBusinessInvite { get; set; }

        // SEO Meta Data
        /// <summary>The active delivery rates, for the shop's structured data (ShopStructuredData.Organization).</summary>
        public IReadOnlyList<Kokomija.Services.ShippingRateFact> ShippingRates { get; set; } = Array.Empty<Kokomija.Services.ShippingRateFact>();

        public string MetaTitle { get; set; } = string.Empty;
        public string MetaDescription { get; set; } = string.Empty;
        public string CanonicalUrl { get; set; } = string.Empty;
    }

    public class HomeDoorViewModel
    {
        public string Name { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        public string? Description { get; set; }

        /// <summary>Only set when the file exists; otherwise the door is a flat brand-colour field.</summary>
        public string? PhotoUrl { get; set; }

        /// <summary>What hangs in the wardrobe before the photo, for the 3D scene: [[kind, colour token], …] (WardrobeItems.ForScene).</summary>
        public string SceneItems { get; set; } = "[]";

        public IReadOnlyList<NavCategoryViewModel> Children { get; set; } = Array.Empty<NavCategoryViewModel>();
    }
    
    public class ColorViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string HexCode { get; set; } = string.Empty;
    }
    
    public class SizeViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }
    
    public class ProductImageViewModel
    {
        public int Id { get; set; }
        public string ImageUrl { get; set; } = string.Empty;
        public string AltText { get; set; } = string.Empty;
        public bool IsPrimary { get; set; }
        public int DisplayOrder { get; set; }
    }
    
    public class ProductTranslationViewModel
    {
        public string CultureCode { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? Slug { get; set; }
    }

    public class CouponBannerViewModel
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string DiscountType { get; set; } = string.Empty;
        public decimal DiscountValue { get; set; }
        public decimal? MinimumOrderAmount { get; set; }
        public DateTime ValidUntil { get; set; }
        public bool IsNew { get; set; }
        public int DaysUntilExpiry { get; set; }
    }
}
