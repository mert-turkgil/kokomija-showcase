using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Account
{
    public class RegisterViewModel
    {
        [Required(ErrorMessage = "Val_EmailRequired")]
        [EmailAddress(ErrorMessage = "Val_EmailInvalid")]
        [Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_FirstNameRequired")]
        [StringLength(100, ErrorMessage = "Val_FirstNameLong")]
        [Display(Name = "First Name")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_LastNameRequired")]
        [StringLength(100, ErrorMessage = "Val_LastNameLong")]
        [Display(Name = "Last Name")]
        public string LastName { get; set; } = string.Empty;

        // Length and character rules come from IdentityOptions (appsettings Identity:Password); the form shows
        // them as a live checklist, so there is no second "confirm password" field
        [Required(ErrorMessage = "Val_PasswordRequired")]
        [StringLength(100)]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string Password { get; set; } = string.Empty;

        [DataType(DataType.Date)]
        [Display(Name = "Date of Birth (Optional)")]
        public DateTime? DateOfBirth { get; set; }

        [Display(Name = "I agree to the Terms & Conditions")]
        [Range(typeof(bool), "true", "true", ErrorMessage = "Val_TermsRequired")]
        public bool AgreeToTerms { get; set; }

        [Display(Name = "Subscribe to newsletter")]
        public bool SubscribeToNewsletter { get; set; }

        public string? ReturnUrl { get; set; }
    }
}
