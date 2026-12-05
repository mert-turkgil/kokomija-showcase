using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Cart
{
    public class UpdateCartItemRequest
    {
        [Required]
        public int ProductId { get; set; }

        public int? ColorId { get; set; }

        public int? SizeId { get; set; }

        public int? PackQuantityId { get; set; }

        [Required]
        [Range(0, 100, ErrorMessage = "Val_QuantityRange0")]
        public int Quantity { get; set; }
    }
}
