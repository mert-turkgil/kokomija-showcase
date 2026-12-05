using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>
    /// Changing a product (admin roadmap 4.2): one task per screen. Each section saves only its own fields, so a
    /// change of price never resends the name, and the business fields exist once (the old page had them twice and
    /// silently kept the wrong copy).
    /// </summary>
    public class ProductEditViewModel
    {
        public static readonly string[] Sections = { "details", "price", "photos", "stock", "ean", "sizeguide" };

        public string Section { get; set; } = "details";

        /// <summary>The stock section: the latest changes, newest first (StockChanges).</summary>
        public List<StockHistoryRow> StockHistory { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();

        // What staff typed in Kody EAN, shown again when something needs fixing
        public Dictionary<int, string?> EanInputs { get; set; } = new();
        public string? Notice { get; set; }
        public string? Error { get; set; }

        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Slug { get; set; }
        public bool IsActive { get; set; }
        public int PackSize { get; set; }
        public string? MainPhoto { get; set; }

        // Name and description
        public string NamePl { get; set; } = string.Empty;
        public string DescriptionPl { get; set; } = string.Empty;
        public string? NameEn { get; set; }
        public string? DescriptionEn { get; set; }
        public int? CategoryId { get; set; }
        public string? EanCode { get; set; }
        public List<DraftCategoryOption> Categories { get; set; } = new();

        // Price
        public decimal Price { get; set; }
        public bool ForBusiness { get; set; }
        public decimal? BusinessPrice { get; set; }
        public int MinBusinessQuantity { get; set; }
        public bool BusinessOnly { get; set; }
        /// <summary>Variants priced differently from the product (the new price will apply to all of them).</summary>
        public int VariantsWithOwnPrice { get; set; }
        public List<ProductPriceHistory> PriceHistory { get; set; } = new();

        // Photos
        public List<ProductImage> Photos { get; set; } = new();

        // Sizes and stock
        public List<Size> Sizes { get; set; } = new();
        public List<Color> Colors { get; set; } = new();
        public List<Size> AllSizes { get; set; } = new();
        public List<Color> AllColors { get; set; } = new();
        /// <summary>"{sizeId}:{colorId}" → the variant (only combinations that exist).</summary>
        public Dictionary<string, ProductVariant> Variants { get; set; } = new();

        // Size guide
        public bool HasSizeGuide { get; set; }
        public bool SizeGuideActive { get; set; } = true;
        public List<string> GuideColumns { get; set; } = new();
        /// <summary>Size name → cells after the first column.</summary>
        public Dictionary<string, List<string>> GuideRows { get; set; } = new();
        public string? GuideInstructions { get; set; }

        /// <summary>The same product in the other packs (ProductGroup).</summary>
        public List<(int Id, string Name, int PackSize, bool IsActive)> Siblings { get; set; } = new();

        public static string Key(int? sizeId, int? colorId) => $"{sizeId}:{colorId}";
    }

    /// <param name="Variant">The size and colour, in words.</param>
    /// <param name="Source">StockSources: order, cancel, return, panel or system.</param>
    public record StockHistoryRow(DateTime ChangedAt, string Variant, int OldQuantity, int NewQuantity, string Source, string? Reference);
}
