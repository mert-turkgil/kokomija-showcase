using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Account
{
    public class UpdateProfileViewModel
    {
        [Required(ErrorMessage = "Val_FirstNameRequired")]
        [StringLength(100, ErrorMessage = "Val_FirstNameLong")]
        [Display(Name = "First Name")]
        public string FirstName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Val_LastNameRequired")]
        [StringLength(100, ErrorMessage = "Val_LastNameLong")]
        [Display(Name = "Last Name")]
        public string LastName { get; set; } = string.Empty;
        
        [Display(Name = "Birthday")]
        public DateTime? Birthday { get; set; }
        
        // Default Shipping Address
        [StringLength(255, ErrorMessage = "Val_AddressLong")]
        [Display(Name = "Address")]
        public string? DefaultAddress { get; set; }
        
        [StringLength(100, ErrorMessage = "Val_CityLong")]
        [Display(Name = "City")]
        public string? DefaultCity { get; set; }
        
        [StringLength(20, ErrorMessage = "Val_PostalLong")]
        [Display(Name = "Postal Code")]
        public string? DefaultPostalCode { get; set; }
        
        [StringLength(100, ErrorMessage = "Val_CountryLong")]
        [Display(Name = "Country")]
        public string? DefaultCountry { get; set; }
    }
}
