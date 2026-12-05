namespace Kokomija.Models.ViewModels.Admin
{
    public class AdminBlogsViewModel
    {
        public string Tab { get; set; } = "published";
        public string? Query { get; set; }
        public int Published { get; set; }
        public int Drafts { get; set; }
        public int Deleted { get; set; }
        public List<AdminBlogRow> Posts { get; set; } = new();
    }

    public record AdminBlogRow(int Id, string Title, string Category, string? PhotoUrl, bool IsPublished, int Views, DateTime Date, string? Slug);

    /// <summary>One article: Polish first, English folded away and translated when left empty.</summary>
    public class AdminBlogFormViewModel
    {
        public int? Id { get; set; }
        public string? TitlePl { get; set; }
        public string? ContentPl { get; set; }
        public string? ExcerptPl { get; set; }
        public string? TitleEn { get; set; }
        public string? ContentEn { get; set; }
        public string? ExcerptEn { get; set; }
        /// <summary>Tags typed with commas ("moda, bawełna"); the blog links each one to its articles.</summary>
        public string? TagsPl { get; set; }
        public string? TagsEn { get; set; }
        public int CategoryId { get; set; }
        public int? ProductId { get; set; }
        public string? ProductName { get; set; }
        public bool Publish { get; set; }
        /// <summary>The article is on the blog now: the form then only saves changes (taking it off is "Ukryj" on the list).</summary>
        public bool IsLive { get; set; }
        public string? PhotoUrl { get; set; }
        public string? LicenseKey { get; set; }
        public List<AdminCouponOption> Categories { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }
}
