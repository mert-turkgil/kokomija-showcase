using System.ComponentModel.DataAnnotations;

namespace Kokomija.Entity
{
    public class Color
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [MaxLength(50)]
        public string Name { get; set; } = string.Empty;

        [Required]
        [MaxLength(7)]
        public string HexCode { get; set; } = string.Empty; // e.g., #FF5733

        [MaxLength(50)]
        public string? DisplayName { get; set; }

        /// <summary>The names customers read, set by staff (Admin → Rozmiary i kolory). Empty on older colours, which fall back to resx Colour_{Name}.</summary>
        [MaxLength(50)]
        public string? NamePl { get; set; }

        [MaxLength(50)]
        public string? NameEn { get; set; }

        public int DisplayOrder { get; set; } = 0;

        public bool IsActive { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Navigation properties
        public ICollection<ProductColor> ProductColors { get; set; } = new List<ProductColor>();
        public ICollection<ProductVariant> ProductVariants { get; set; } = new List<ProductVariant>();
    }
}
