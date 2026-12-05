using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    public class ApplicationUser : IdentityUser
    {
        [MaxLength(100)]
        public string? FirstName { get; set; }

        [MaxLength(100)]
        public string? LastName { get; set; }

        [MaxLength(100)]
        public string? StripeCustomerId { get; set; }

        [MaxLength(100)]
        public string? DefaultPaymentMethodId { get; set; }

        // Birthday for special coupons
        public DateTime? Birthday { get; set; }
        
        // Default Shipping Address
        [MaxLength(255)]
        public string? DefaultAddress { get; set; }
        
        [MaxLength(100)]
        public string? DefaultCity { get; set; }
        
        [MaxLength(20)]
        public string? DefaultPostalCode { get; set; }
        
        [MaxLength(100)]
        public string? DefaultCountry { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? LastLoginAt { get; set; }

        public bool IsActive { get; set; } = true;

        // VIP Status (based on total spending)
        public string VipTier { get; set; } = "None"; // None, Bronze, Silver, Gold, Platinum
        
        [Column(TypeName = "decimal(18,2)")]
        public decimal TotalSpent { get; set; } = 0;

        // What the shopper chose, so it follows them to any device (UserChoiceService)
        [MaxLength(10)]
        public string? PreferredLanguage { get; set; }

        [MaxLength(10)]
        public string? PreferredTheme { get; set; }

        public bool CookieAnalytics { get; set; }

        /// <summary>
        /// The customer asked to be told by e-mail when something on their wishlist gets cheaper or a coupon covers it.
        /// Off until they switch it on (it is marketing, so it needs their word); the time records when they chose.
        /// </summary>
        public bool WishlistAlerts { get; set; }
        public DateTime? WishlistAlertsChangedAt { get; set; }

        public bool CookieMarketing { get; set; }

        [MaxLength(10)]
        public string? CookieConsentVersion { get; set; }

        public DateTime? CookieConsentAt { get; set; }

        // Business profile for B2B customers
        public BusinessProfile? BusinessProfile { get; set; }

        // Navigation properties for orders
        public ICollection<Order> Orders { get; set; } = new List<Order>();

        // Navigation properties for saved payment methods
        public ICollection<PaymentMethod> PaymentMethods { get; set; } = new List<PaymentMethod>();

        // Navigation for NIP verification logs
        public ICollection<NIPVerificationLog> NIPVerificationLogs { get; set; } = new List<NIPVerificationLog>();
    }
}
