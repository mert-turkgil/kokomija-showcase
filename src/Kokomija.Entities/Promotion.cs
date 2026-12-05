using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    /// <summary>What a promotion covers.</summary>
    public enum PromotionScope
    {
        /// <summary>The products chosen one by one (<see cref="Promotion.Products"/>).</summary>
        Products = 0,
        /// <summary>A category with all its subcategories.</summary>
        Category = 1,
        /// <summary>Everything in the shop.</summary>
        Shop = 2,
    }

    /// <summary>
    /// A sale (Promocja): a percentage off the regular price of what it covers, between two moments, after which the price is
    /// the regular one again by itself. No price is ever rewritten: the shop reads the sale price through PromotionRules. An
    /// ended promotion stays, because it is part of the "lowest price in the 30 days before" (Omnibus) of a later one.
    /// </summary>
    public class Promotion
    {
        [Key]
        public int Id { get; set; }

        /// <summary>What staff call it, such as "Black Friday". Shoppers don't see it.</summary>
        [Required]
        [MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        /// <summary>Percent off the regular price, 1–90.</summary>
        public int Percent { get; set; }

        public PromotionScope Scope { get; set; }

        /// <summary>The category of a <see cref="PromotionScope.Category"/> promotion (its subcategories count too).</summary>
        public int? CategoryId { get; set; }
        [ForeignKey(nameof(CategoryId))]
        public Category? Category { get; set; }

        /// <summary>UTC. Staff choose days: the sale runs from midnight of the first to the end of the last, in Polish time.</summary>
        public DateTime StartsAt { get; set; }

        /// <summary>UTC, the first moment the sale no longer runs.</summary>
        public DateTime EndsAt { get; set; }

        /// <summary>When staff pressed "Zakończ teraz" (<see cref="EndsAt"/> moved to that moment).</summary>
        public DateTime? EndedEarlyAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [MaxLength(256)]
        public string? CreatedBy { get; set; }

        public ICollection<PromotionProduct> Products { get; set; } = new List<PromotionProduct>();
    }

    /// <summary>One product chosen for a <see cref="PromotionScope.Products"/> promotion.</summary>
    public class PromotionProduct
    {
        public int PromotionId { get; set; }
        public Promotion Promotion { get; set; } = null!;

        public int ProductId { get; set; }
        public Product Product { get; set; } = null!;
    }
}
