using Kokomija.Models.ViewModels.Layout;

namespace Kokomija.Models.ViewModels
{
    /// <summary>
    /// The product page (Views/Product/Details.cshtml), built by ProductPageService from the database: everything
    /// the shopper sees and everything the size × colour picker needs. No entity reaches the view.
    /// </summary>
    public class ProductPageViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string MetaDescription { get; set; } = string.Empty;
        public string? MetaKeywords { get; set; }
        public string CanonicalUrl { get; set; } = string.Empty;


        public string? CategoryName { get; set; }
        public string? CategoryUrl { get; set; }

        public List<ProductPageImage> Images { get; set; } = new();
        public string ShareImageUrl { get; set; } = string.Empty;

        // ---------- Price ----------
        public int PackSize { get; set; } = 1;
        public decimal Price { get; set; }

        /// <summary>The price without any code or business terms (a running promotion's price counts): what search engines and
        /// social cards are told.</summary>
        public decimal PublicPrice { get; set; }

        /// <summary>Struck through when lower: the retail price, or for a sale the lowest price of the 30 days before it.</summary>
        public decimal? WasPrice { get; set; }

        /// <summary>A running sale (<see cref="ProductCardPriceKind.Sale"/>): its reduction from that lowest price, and its end (UTC).</summary>
        public int? SalePercent { get; set; }
        public DateTime? SaleEndsAt { get; set; }
        public decimal? PricePerPiece { get; set; }
        public ProductCardPriceKind PriceKind { get; set; }
        public string? WelcomeCode { get; set; }
        public int MinBusinessQuantity { get; set; }

        /// <summary>The same product in other pack sizes (sibling products of one ProductGroup), smallest first.</summary>
        public List<ProductPackOption> Packs { get; set; } = new();

        // ---------- Variants ----------
        public List<ProductCardOption> Colors { get; set; } = new();
        public List<ProductCardOption> Sizes { get; set; } = new();
        public List<ProductPageVariant> Variants { get; set; } = new();
        public bool HasStock { get; set; }

        // ---------- Facts ----------
        public string? Ean { get; set; }
        public FreeShippingOfferViewModel? FreeShipping { get; set; }
        public decimal? CheapestShipping { get; set; }
        public List<ProductShippingRate> ShippingRates { get; set; } = new();
        public int ReturnDays { get; set; } = Kokomija.Services.ReturnWindow.Days;
        public ProductSizeGuideViewModel? SizeGuide { get; set; }
        public List<CouponCardViewModel> Coupons { get; set; } = new();

        // ---------- Shopper ----------
        public bool IsAuthenticated { get; set; }
        public bool InWishlist { get; set; }
        public string LoginUrl { get; set; } = string.Empty;

        // ---------- Reviews ----------
        public List<ProductReviewViewModel> Reviews { get; set; } = new();

        /// <summary>This shopper's own review of the product, which nobody else sees until it's approved.</summary>
        public Kokomija.Entity.ReviewStatus? MyReviewStatus { get; set; }
        public string? MyReviewReason { get; set; }
        /// <summary>Every published review of the pack group (Reviews holds the newest ones).</summary>
        public int ReviewCount { get; set; }
        public decimal AverageRating { get; set; }
        /// <summary>The page with every review, when there are more than it shows.</summary>
        public string? AllReviewsUrl { get; set; }

        /// <summary>Products from the same category (not the sibling packs), shown as product cards.</summary>
        public List<int> RelatedProductIds { get; set; } = new();

        /// <summary>Google's product data (ShopStructuredData.Product), written by the view with JsonLd.Script.</summary>
        public Dictionary<string, object?>? StructuredData { get; set; }
    }

    public record ProductPageImage(string Url, string Alt, int? ColorId);

    public record ProductShippingRate(string Name, decimal Price, decimal? FreeFrom, bool PolandOnly);

    public record ProductPackOption(string Label, string Url, int PackSize, decimal Price, decimal? PricePerPiece, bool IsCurrent, bool IsCheapestPerPiece);

    /// <summary>One buyable variant: size, colour, pack, stock and its SKU.</summary>
    public record ProductPageVariant(int? SizeId, int? ColorId, int? PackQuantityId, int Stock, string? Sku);

    public class ProductSizeGuideViewModel
    {
        public string? ChartImageUrl { get; set; }
        public string? Instructions { get; set; }

        /// <summary>The size table: a header row, then one row per size (from SizeGuide.SizeDataJson).</summary>
        public List<List<string>> Table { get; set; } = new();
    }

    public class ProductReviewViewModel
    {
        public string Author { get; set; } = string.Empty;
        public int Rating { get; set; }

        /// <summary>Plain text: shown encoded, line breaks kept.</summary>
        public string Text { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public bool IsVerifiedPurchase { get; set; }
        public string? ShopReply { get; set; }
    }
}
