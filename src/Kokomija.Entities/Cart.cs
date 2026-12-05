using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    public class Cart
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string UserId { get; set; } = string.Empty;
        
        [ForeignKey("UserId")]
        public ApplicationUser User { get; set; } = null!;

        public int ProductId { get; set; }
        
        [ForeignKey("ProductId")]
        public Product Product { get; set; } = null!;

        public int? ColorId { get; set; }
        
        [ForeignKey("ColorId")]
        public Color? Color { get; set; }

        public int? SizeId { get; set; }
        
        [ForeignKey("SizeId")]
        public Size? Size { get; set; }

        /// <summary>The pack, when the product has variants in more than one pack (1/5/6/8…).</summary>
        public int? PackQuantityId { get; set; }

        [ForeignKey("PackQuantityId")]
        public PackQuantity? PackQuantity { get; set; }

        [Required]
        public int Quantity { get; set; } = 1;

        public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    }
}
