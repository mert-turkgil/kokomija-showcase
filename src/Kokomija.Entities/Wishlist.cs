using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity;

public class Wishlist
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;

    [ForeignKey(nameof(UserId))]
    public ApplicationUser User { get; set; } = null!;

    [Required]
    public int ProductId { get; set; }

    [ForeignKey(nameof(ProductId))]
    public Product Product { get; set; } = null!;

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The lowest price the customer was told about (or saw when alerts started watching). A wishlist alert says
    /// "cheaper" only below it, so a price that goes up and back down is never sold as a new deal.
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? NotifiedPrice { get; set; }
}
