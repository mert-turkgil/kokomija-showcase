namespace Kokomija.Models.ViewModels.Blog
{
    /// <summary>One article, as the shopper reads it (and as staff preview it).</summary>
    public class BlogDetailsViewModel
    {
        public int Id { get; set; }
        /// <summary>Set when staff look at an article that isn't published: its id, for the way back to the form.</summary>
        public int? PreviewOf { get; set; }

        public string Title { get; set; } = string.Empty;
        public string Slug { get; set; } = string.Empty;
        /// <summary>The editor's HTML. The view shows it only through SafeHtml.CleanArticle.</summary>
        public string Content { get; set; } = string.Empty;
        public string? Photo { get; set; }
        public string AuthorName { get; set; } = string.Empty;
        public string TopicName { get; set; } = string.Empty;
        public string? TopicUrl { get; set; }

        /// <summary>In shop time.</summary>
        public DateTime? Published { get; set; }
        /// <summary>In shop time; only when the article changed on a later day than it was published.</summary>
        public DateTime? Updated { get; set; }
        /// <summary>The stored UTC instants, for search engines.</summary>
        public DateTime? PublishedUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }

        public IReadOnlyList<BlogTagViewModel> Tags { get; set; } = Array.Empty<BlogTagViewModel>();
        public int ReadingMinutes { get; set; }
        public int WordCount { get; set; }

        public IReadOnlyList<BlogCardViewModel> Related { get; set; } = Array.Empty<BlogCardViewModel>();
        /// <summary>The product the article is about, when it can still be bought.</summary>
        public int? ProductId { get; set; }

        public string MetaDescription { get; set; } = string.Empty;
        public string MetaKeywords { get; set; } = string.Empty;
        /// <summary>Absolute, in this language.</summary>
        public string CanonicalUrl { get; set; } = string.Empty;
        public string BlogUrl { get; set; } = "/";
    }

    public record BlogTagViewModel(string Name, string Url);
}
