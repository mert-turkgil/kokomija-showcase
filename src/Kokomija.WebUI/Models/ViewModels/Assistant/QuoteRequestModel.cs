using System.ComponentModel.DataAnnotations;

namespace Kokomija.Models.ViewModels.Assistant
{
    /// <summary>A wholesale quote request sent by the shop assistant (assistant.js) as JSON.</summary>
    public class QuoteRequestModel
    {
        [Required, StringLength(600, MinimumLength = 2)]
        public string Products { get; set; } = string.Empty;

        [Required, StringLength(80, MinimumLength = 1)]
        public string Quantity { get; set; } = string.Empty;

        [Required, StringLength(160, MinimumLength = 2)]
        public string Company { get; set; } = string.Empty;

        [StringLength(20)]
        public string? Nip { get; set; }

        [Required, EmailAddress, StringLength(254)]
        public string Email { get; set; } = string.Empty;

        [StringLength(40)]
        public string? Phone { get; set; }

        [StringLength(1000)]
        public string? Message { get; set; }

        /// <summary>Hidden from people; a bot that fills every field fills this one too.</summary>
        public string? Website { get; set; }

        /// <summary>Cloudflare Turnstile token (when the widget is configured).</summary>
        public string? TurnstileToken { get; set; }
    }
}
