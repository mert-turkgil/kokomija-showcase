using System.ComponentModel.DataAnnotations;

namespace Kokomija.Entity
{
    /// <summary>Who has the next move. Stored as a number, so the order must not change.</summary>
    public enum SupportStatus
    {
        WaitingForShop = 0,
        WaitingForCustomer = 1,
        Closed = 2
    }

    /// <summary>One conversation between a customer and the shop. A guest has no account and reaches it through <see cref="AccessToken"/>.</summary>
    public class SupportTicket
    {
        public int Id { get; set; }

        public string? UserId { get; set; }
        public ApplicationUser? User { get; set; }

        [StringLength(100)]
        public string? GuestName { get; set; }

        [StringLength(256)]
        public string? GuestEmail { get; set; }

        /// <summary>The secret in a guest's e-mail link.</summary>
        [StringLength(64)]
        public string AccessToken { get; set; } = string.Empty;

        [StringLength(200)]
        public string Subject { get; set; } = string.Empty;

        /// <summary>One of SupportCategories.All.</summary>
        [StringLength(20)]
        public string Category { get; set; } = "general";

        public int? OrderId { get; set; }
        public Order? Order { get; set; }

        public SupportStatus Status { get; set; } = SupportStatus.WaitingForShop;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime LastMessageAt { get; set; } = DateTime.UtcNow;
        public DateTime? ClosedAt { get; set; }

        public ICollection<SupportMessage> Messages { get; set; } = new List<SupportMessage>();
    }

    public class SupportMessage
    {
        public int Id { get; set; }

        public int TicketId { get; set; }
        public SupportTicket? Ticket { get; set; }

        public bool IsFromStaff { get; set; }

        [StringLength(150)]
        public string AuthorName { get; set; } = string.Empty;

        [StringLength(4000)]
        public string Text { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<SupportAttachment> Attachments { get; set; } = new List<SupportAttachment>();
    }

    /// <summary>A photo, redrawn and kept outside wwwroot. It's only served through SupportController.Photo, after a check.</summary>
    public class SupportAttachment
    {
        public int Id { get; set; }

        public int MessageId { get; set; }
        public SupportMessage? Message { get; set; }

        [StringLength(60)]
        public string FileName { get; set; } = string.Empty;
    }
}
