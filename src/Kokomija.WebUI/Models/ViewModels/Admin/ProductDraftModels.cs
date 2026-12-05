using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>
    /// The answers of the "Add a product" form, kept as JSON in ProductDraft.DataJson until publishing. One draft
    /// becomes one product per chosen pack (the shop's packs are sibling products in one ProductGroup).
    /// </summary>
    public class ProductDraftData
    {
        public List<DraftPhoto> Photos { get; set; } = new();

        public string? NamePl { get; set; }
        public string? DescriptionPl { get; set; }
        /// <summary>Optional: filled by automatic translation at publishing when left empty.</summary>
        public string? NameEn { get; set; }
        public string? DescriptionEn { get; set; }
        public int? CategoryId { get; set; }

        public List<DraftPack> Packs { get; set; } = new();
        public bool ForBusiness { get; set; }
        public bool BusinessOnly { get; set; }
        public int MinBusinessQuantity { get; set; }

        public List<int> SizeIds { get; set; } = new();
        public List<int> ColorIds { get; set; } = new();

        /// <summary>Pieces in stock per pack × size × colour, keyed by <see cref="StockKey"/>.</summary>
        public Dictionary<string, int> Stock { get; set; } = new();

        /// <summary>Packs already in the shop when publishing stopped half way (a retry creates only the rest).</summary>
        public List<int> PublishedProductIds { get; set; } = new();
        public int? PublishedGroupId { get; set; }

        public static string StockKey(int pack, int sizeId, int colorId) => $"{pack}:{sizeId}:{colorId}";

        public int StockFor(int pack, int sizeId, int colorId) =>
            Stock.TryGetValue(StockKey(pack, sizeId, colorId), out var n) ? n : 0;
    }

    public class DraftPhoto
    {
        public string File { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
    }

    /// <param name="Quantity">Pieces in the pack (1 = sold one by one).</param>
    public class DraftPack
    {
        public int Quantity { get; set; }
        public decimal? Price { get; set; }
        public decimal? BusinessPrice { get; set; }
    }

    /// <summary>One screen of the form: the draft, its answers, and the lists the step chooses from.</summary>
    public class ProductDraftStepViewModel
    {
        public const int StepCount = 6;

        public int DraftId { get; set; }
        public int Step { get; set; }
        public int ReachedStep { get; set; }
        public ProductDraftData Data { get; set; } = new();
        public DateTime UpdatedAt { get; set; }

        /// <summary>Field → message (resx key already resolved), shown next to the field.</summary>
        public Dictionary<string, string> Errors { get; set; } = new();
        public string? Notice { get; set; }

        public List<DraftCategoryOption> Categories { get; set; } = new();
        public List<PackQuantity> PackOptions { get; set; } = new();
        public List<Size> Sizes { get; set; } = new();
        public List<Color> Colors { get; set; } = new();
    }

    /// <param name="Label">"Damskie › Majtki" for a subcategory.</param>
    public record DraftCategoryOption(int Id, string Label, bool IsTop);

    /// <summary>A draft in the list of unfinished products.</summary>
    public record DraftListItem(int Id, string? Title, int Step, string? PhotoUrl, string? CreatedBy, DateTime UpdatedAt);

    /// <summary>What publishing created (one product per pack) or why it stopped.</summary>
    public class DraftPublishResult
    {
        public bool Success { get; set; }
        public List<(int ProductId, string Name, int PackSize)> Created { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
        public string? Error { get; set; }
        public bool TranslationFailed { get; set; }
    }
}
