using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    public class ProductVariant
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int ProductId { get; set; }
        [ForeignKey("ProductId")]
        public Product Product { get; set; } = null!;

        public int? SizeId { get; set; }
        [ForeignKey("SizeId")]
        public Size? Size { get; set; }

        public int? ColorId { get; set; }
        [ForeignKey("ColorId")]
        public Color? Color { get; set; }

        /// <summary>
        /// Optional: Pack quantity for this variant (5-pack, 6-pack, 8-pack, etc.)
        /// Allows same product to be sold in different pack sizes
        /// </summary>
        public int? PackQuantityId { get; set; }
        [ForeignKey("PackQuantityId")]
        public PackQuantity? PackQuantity { get; set; }

        [Required]
        [MaxLength(50)]
        public string SKU { get; set; } = string.Empty;

        /// <summary>This size and colour's own barcode (GTIN). Empty means the pack's code, Product.EanCode.</summary>
        [MaxLength(14)]
        public string? EanCode { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal Price { get; set; }

        [Required]
        public int StockQuantity { get; set; }

        [Required]
        [MaxLength(100)]
        public string StripePriceId { get; set; } = string.Empty;

        [MaxLength(100)]
        public string? BusinessStripePriceId { get; set; }

        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
    }
}
