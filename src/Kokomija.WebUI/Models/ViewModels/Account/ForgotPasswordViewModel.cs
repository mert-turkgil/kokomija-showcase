using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Account
{
    public class ForgotPasswordViewModel
    {
        [Required(ErrorMessage = "Val_EmailRequired")]
        [EmailAddress(ErrorMessage = "Val_EmailInvalid")]
        [Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;
    }
}
