using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels
{
    public class WithdrawalViewModel
    {
        [Required(ErrorMessage = "Val_NameRequired")]
        [StringLength(100, ErrorMessage = "Val_NameLong")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_WithdrawalOrderRequired")]
        [StringLength(50, ErrorMessage = "Val_WithdrawalOrderLong")]
        public string OrderNumber { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_EmailRequired")]
        [EmailAddress(ErrorMessage = "Val_EmailInvalid")]
        public string Email { get; set; } = string.Empty;

        // Empty means the whole order
        [StringLength(1000, ErrorMessage = "Val_MessageLong")]
        public string? Items { get; set; }
    }
}
