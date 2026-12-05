using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Cart
{
    public class CartAddRequest
    {
        [Required]
        public int ProductId { get; set; }

        public int? ColorId { get; set; }

        public int? SizeId { get; set; }

        public int? PackQuantityId { get; set; }

        [Required]
        [Range(1, 100, ErrorMessage = "Val_QuantityRange1")]
        public int Quantity { get; set; } = 1;
    }
}
