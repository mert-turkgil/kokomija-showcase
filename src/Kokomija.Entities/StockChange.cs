using System.ComponentModel.DataAnnotations;

namespace Kokomija.Entity
{
    /// <summary>
    /// One change of a size and colour's stock, written by the save that made it (StockHistoryInterceptor): from how many to how
    /// many, when, and why (an order, a cancellation, a return, a change in the panel by someone).
    /// </summary>
    public class StockChange
    {
        [Key]
        public int Id { get; set; }

        public int ProductVariantId { get; set; }
        public ProductVariant ProductVariant { get; set; } = null!;

        /// <summary>The product, kept for its list (no key of its own: a product's variants already go with it).</summary>
        public int ProductId { get; set; }

        public int OldQuantity { get; set; }
        public int NewQuantity { get; set; }
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;

        /// <summary>order, cancel, return, panel or system (StockSources).</summary>
        [MaxLength(20)]
        public string Source { get; set; } = "system";

        /// <summary>The order number, the return, or who changed it in the panel.</summary>
        [MaxLength(256)]
        public string? Reference { get; set; }
    }
}
