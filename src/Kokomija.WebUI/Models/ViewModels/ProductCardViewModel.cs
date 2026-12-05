namespace Kokomija.Models.ViewModels
{
    /// <summary>
    /// One product card (ProductCard view component): what the shopper sees on the shelf and what quick add
    /// needs to put the right variant in the cart. Prices are worked out in the component, not in the view.
    /// </summary>
    public class ProductCardViewModel
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;

        /// <summary>Main photo, or null when the product has none on disk (the card then shows its own placeholder).</summary>
        public string? ImageUrl { get; set; }
        public string ImageAlt { get; set; } = string.Empty;

        /// <summary>Second photo, shown when the pointer rests on the card.</summary>
        public string? SecondImageUrl { get; set; }

        public int PackSize { get; set; } = 1;
        public bool IsNew { get; set; }
        public bool HasStock { get; set; }
        public int TotalStock { get; set; }
        public bool IsLowStock => HasStock && TotalStock <= 5;

        /// <summary>The price of one item (one pack) for this shopper: retail, business, or retail with the welcome code.</summary>
        public decimal Price { get; set; }

        /// <summary>
        /// Struck through when <see cref="Price"/> is lower: the retail price, or for a sale the lowest price of the 30 days before it.
        /// </summary>
        public decimal? WasPrice { get; set; }

        /// <summary>A sale's reduction from that lowest price (<see cref="ProductCardPriceKind.Sale"/>).</summary>
        public int? SalePercent { get; set; }

        /// <summary>Price per piece of a pack (null for single items).</summary>
        public decimal? PricePerPiece { get; set; }

        public ProductCardPriceKind PriceKind { get; set; }

        /// <summary>The code behind a <see cref="ProductCardPriceKind.WelcomeCode"/> price.</summary>
        public string? WelcomeCode { get; set; }

        /// <summary>Best coupon percentage for this product, mentioned under a regular price.</summary>
        public decimal? CouponPercent { get; set; }

        public List<ProductCardOption> Colors { get; set; } = new();
        public List<ProductCardOption> Sizes { get; set; } = new();

        /// <summary>Every active variant with its stock, so quick add can grey out what is sold out.</summary>
        public List<ProductCardVariant> Variants { get; set; } = new();

        /// <summary>Exactly one variant can be bought: quick add puts it in the cart without asking.</summary>
        public ProductCardVariant? OnlyVariant { get; set; }

        public bool IsAuthenticated { get; set; }
        public bool InWishlist { get; set; }
    }

    public enum ProductCardPriceKind
    {
        Regular,
        Business,
        WelcomeCode,
        /// <summary>A running promotion's price (PromotionRules).</summary>
        Sale
    }

    public class ProductCardOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;

        /// <summary>Colours only: a validated #hex, and whether it is light enough to need a ring on white.</summary>
        public string? Hex { get; set; }
        public bool IsLight { get; set; }
    }

    public record ProductCardVariant(int? SizeId, int? ColorId, int? PackQuantityId, int Stock);
}
