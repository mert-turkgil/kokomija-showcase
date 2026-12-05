namespace Kokomija.Entity
{
    /// <summary>
    /// One announcement staff send to newsletter subscribers: a coupon, a new product, a new article or their own
    /// message. Staff see the e-mail before it goes; nothing is sent to everyone by itself. It goes out in the background
    /// (NewsletterWorker), to confirmed subscribers who chose its topic, each with their own way out.
    /// </summary>
    public class NewsletterIssue
    {
        public int Id { get; set; }

        public NewsletterKind Kind { get; set; }

        /// <summary>Who gets it: subscribers who kept this topic on.</summary>
        public NewsletterTopic Topic { get; set; }

        /// <summary>The coupon, product or article it is about; null for a message.</summary>
        public int? ItemId { get; set; }

        public string TitlePl { get; set; } = string.Empty;
        public string TitleEn { get; set; } = string.Empty;
        public string TextPl { get; set; } = string.Empty;
        public string TextEn { get; set; } = string.Empty;

        /// <summary>Where the button leads, a shop address in each language ("/pl/kategoria/damskie").</summary>
        public string LinkPl { get; set; } = string.Empty;
        public string LinkEn { get; set; } = string.Empty;

        /// <summary>A photo to show (the product's or the article's), a path on the site.</summary>
        public string? Image { get; set; }

        public string? CreatedBy { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public NewsletterIssueStatus Status { get; set; } = NewsletterIssueStatus.Draft;
        public DateTime? QueuedAt { get; set; }
        public DateTime? FinishedAt { get; set; }

        /// <summary>Subscribers it was meant for when staff pressed Send.</summary>
        public int Recipients { get; set; }
        public int Sent { get; set; }
        public int Failed { get; set; }

        /// <summary>The last subscription id handled: sending goes in id order, so a restart carries on where it stopped.</summary>
        public int CursorId { get; set; }
    }

    public enum NewsletterKind
    {
        Coupon,
        Product,
        Article,
        Message,
        /// <summary>A Promocja (Sprzedaż → Promocje): what is cheaper, by how much and until when.</summary>
        Promotion
    }

    public enum NewsletterTopic
    {
        /// <summary>Sales and coupons (NewsletterSubscription.ReceiveDiscountNotifications).</summary>
        Discounts,
        /// <summary>New products (ReceiveNewProductNotifications).</summary>
        Products,
        /// <summary>New articles (ReceiveArticleNotifications).</summary>
        Articles
    }

    public enum NewsletterIssueStatus
    {
        /// <summary>Written, not sent: staff are looking at it.</summary>
        Draft,
        /// <summary>Staff pressed Send; the worker is sending it.</summary>
        Sending,
        Sent,
        Cancelled
    }
}
