using Kokomija.Entity;
using Kokomija.Services;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>Newsletter (AdminNewsletterController): who listens, what was sent.</summary>
    public class AdminNewsletterViewModel
    {
        public NewsletterAudience Audience { get; set; } = new(0, 0, 0, 0, 0);
        public IReadOnlyList<AdminNewsletterRow> Issues { get; set; } = Array.Empty<AdminNewsletterRow>();
    }

    public record AdminNewsletterRow(int Id, NewsletterKind Kind, NewsletterTopic Topic, string Title, NewsletterIssueStatus Status, DateTime CreatedAt,
        DateTime? QueuedAt, DateTime? FinishedAt, int Recipients, int Sent, int Failed);

    /// <summary>The announcement form: what it is about, and its words in Polish (English optional).</summary>
    public class AdminNewsletterForm
    {
        public int? IssueId { get; set; }
        public NewsletterKind Kind { get; set; }
        /// <summary>The coupon, product or article chosen.</summary>
        public int? ItemId { get; set; }
        public string? ProductName { get; set; }

        public string? TitlePl { get; set; }
        public string? TextPl { get; set; }
        public string? TitleEn { get; set; }
        public string? TextEn { get; set; }

        /// <summary>Only for a message: who gets it, and where its button leads ("products", "blog", "home", "category:{slug}").</summary>
        public NewsletterTopic Topic { get; set; } = NewsletterTopic.Discounts;
        public string? LinkTarget { get; set; } = "products";

        public List<AdminCouponOption> Coupons { get; set; } = new();
        public List<AdminCouponOption> Articles { get; set; } = new();
        public List<AdminCouponOption> Promotions { get; set; } = new();

        /// <summary>The list to choose from for this kind (a coupon, a promotion or an article).</summary>
        public List<AdminCouponOption> Choices => Kind switch
        {
            NewsletterKind.Coupon => Coupons,
            NewsletterKind.Promotion => Promotions,
            _ => Articles
        };
        public List<AdminCouponOption> Categories { get; set; } = new();
        public NewsletterAudience Audience { get; set; } = new(0, 0, 0, 0, 0);
        public Dictionary<string, string> Errors { get; set; } = new();

        public NewsletterTopic TopicOfKind => Kind switch
        {
            NewsletterKind.Coupon or NewsletterKind.Promotion => NewsletterTopic.Discounts,
            NewsletterKind.Product => NewsletterTopic.Products,
            NewsletterKind.Article => NewsletterTopic.Articles,
            _ => Topic
        };
    }

    public class AdminNewsletterPreviewViewModel
    {
        public int Id { get; set; }
        public NewsletterKind Kind { get; set; }
        public NewsletterTopic Topic { get; set; }
        public NewsletterIssueStatus Status { get; set; }
        public string TitlePl { get; set; } = string.Empty;
        /// <summary>Who would get it now (a draft), or who it went to.</summary>
        public int Recipients { get; set; }
        public int Sent { get; set; }
        public int Failed { get; set; }
        public string? Me { get; set; }
    }
}
