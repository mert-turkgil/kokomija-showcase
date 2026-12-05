using System.ComponentModel.DataAnnotations;

namespace Kokomija.Entity
{
    /// <summary>
    /// One change a person made in the shop panel (StaffActionRecorder writes it after every button that changes something):
    /// who, when, which page's action and on what. Shown under Ustawienia → Zespół, and on an order's page for that order.
    /// Form fields are never kept: no passwords, messages or prices, only the action and the id it was done on.
    /// </summary>
    public class StaffAction
    {
        [Key]
        public long Id { get; set; }

        public DateTime At { get; set; }

        [Required]
        [MaxLength(450)]
        public string UserId { get; set; } = string.Empty;

        /// <summary>The account's e-mail at the time, so the record still reads after the account goes.</summary>
        [MaxLength(256)]
        public string UserName { get; set; } = string.Empty;

        /// <summary>The panel's page, its controller's name without "Controller" (AdminOrders).</summary>
        [Required]
        [MaxLength(60)]
        public string Area { get; set; } = string.Empty;

        /// <summary>The button's action (Ship, Refund, SaveStock…).</summary>
        [Required]
        [MaxLength(60)]
        public string Action { get; set; } = string.Empty;

        /// <summary>What it was done on: the order's, product's or customer's id, when the action names one.</summary>
        [MaxLength(64)]
        public string? TargetId { get; set; }

        /// <summary>The panel page the button was on (its path), to open it again from the record.</summary>
        [MaxLength(300)]
        public string? Page { get; set; }
    }
}
