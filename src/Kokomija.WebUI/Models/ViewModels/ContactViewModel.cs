using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels
{
    public class ContactViewModel
    {
        [Required(ErrorMessage = "Val_NameRequired")]
        [StringLength(100, ErrorMessage = "Val_NameLong")]
        [Display(Name = "Full Name")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_EmailRequired")]
        [EmailAddress(ErrorMessage = "Val_EmailInvalid")]
        [Display(Name = "Email Address")]
        public string Email { get; set; } = string.Empty;

        [Phone(ErrorMessage = "Val_PhoneInvalid")]
        [Display(Name = "Phone Number")]
        public string? Phone { get; set; }

        [Required(ErrorMessage = "Val_SubjectRequired")]
        [StringLength(200, ErrorMessage = "Val_SubjectLong")]
        [Display(Name = "Subject")]
        public string Subject { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_MessageRequired")]
        [StringLength(2000, ErrorMessage = "Val_MessageLong")]
        [MinLength(10, ErrorMessage = "Val_MessageShort")]
        [Display(Name = "Message")]
        public string Message { get; set; } = string.Empty;

        // Meta data for SEO
        public string MetaTitle { get; set; } = "Contact Us - Kokomija";
        public string MetaDescription { get; set; } = "Get in touch with Kokomija. Contact us for any questions about our products, orders, or services.";
        public string MetaKeywords { get; set; } = "contact, customer service, support, kokomija";
        public string CanonicalUrl { get; set; } = "/Home/Contact";
    }
}
