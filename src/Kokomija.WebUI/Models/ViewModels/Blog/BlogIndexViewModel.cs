using Microsoft.AspNetCore.WebUtilities;

namespace Kokomija.Models.ViewModels.Blog
{
    /// <summary>The blog's list: the newest article large, the rest in a grid, narrowed by a topic, a tag or a search.</summary>
    public class BlogIndexViewModel
    {
        /// <summary>The newest article, shown large. Only on the first page of the whole list.</summary>
        public BlogCardViewModel? Lead { get; set; }
        public IReadOnlyList<BlogCardViewModel> Posts { get; set; } = Array.Empty<BlogCardViewModel>();

        /// <summary>Topics that have at least one article, in the shop's order.</summary>
        public IReadOnlyList<BlogTopicViewModel> Topics { get; set; } = Array.Empty<BlogTopicViewModel>();
        /// <summary>Tags of the articles in this language, the most used first.</summary>
        public IReadOnlyList<string> Tags { get; set; } = Array.Empty<string>();

        public BlogTopicViewModel? Topic { get; set; }
        /// <summary>The address named a topic the shop doesn't have: the page is a 404.</summary>
        public bool TopicMissing { get; set; }
        public string? Tag { get; set; }
        public string? Search { get; set; }
        public bool IsNarrowed => Topic != null || !string.IsNullOrEmpty(Tag) || !string.IsNullOrEmpty(Search);

        public int Page { get; set; } = 1;
        public int Pages { get; set; } = 1;
        /// <summary>Articles that answer the topic, tag or search, on every page together.</summary>
        public int Found { get; set; }
        /// <summary>False when the shop has published nothing yet: a different empty page from "nothing matches".</summary>
        public bool HasArticles { get; set; }

        /// <summary>The blog's address in this language, without a query.</summary>
        public string BlogUrl { get; set; } = "/";

        public string TopicUrl(BlogTopicViewModel topic) => QueryHelpers.AddQueryString(BlogUrl, "category", topic.Slug);
        public string TagUrl(string tag) => QueryHelpers.AddQueryString(BlogUrl, "tag", tag);

        /// <summary>The same list on another page: the topic, tag or search stays.</summary>
        public string PageUrl(int page)
        {
            var query = new Dictionary<string, string?>();
            if (Topic != null) query["category"] = Topic.Slug;
            if (!string.IsNullOrEmpty(Tag)) query["tag"] = Tag;
            if (!string.IsNullOrEmpty(Search)) query["search"] = Search;
            if (page > 1) query["page"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return QueryHelpers.AddQueryString(BlogUrl, query);
        }

        /// <summary>Page numbers to offer: the first, the last and the ones around the current; 0 stands for a gap.</summary>
        public IEnumerable<int> PageNumbers()
        {
            var last = 0;
            for (var page = 1; page <= Pages; page++)
            {
                if (page != 1 && page != Pages && Math.Abs(page - Page) > 1)
                    continue;
                if (page - last > 1)
                    yield return 0;
                yield return last = page;
            }
        }
    }

    public class BlogTopicViewModel
    {
        public int Id { get; set; }
        public string Slug { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Articles { get; set; }
    }

    /// <summary>One article in a list.</summary>
    public class BlogCardViewModel
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Lead { get; set; } = string.Empty;
        /// <summary>The photo's address, or null when there is none (or its file is gone): the card then shows the sewn label.</summary>
        public string? Photo { get; set; }
        public string TopicName { get; set; } = string.Empty;
        public string? TopicUrl { get; set; }
        /// <summary>In shop time.</summary>
        public DateTime? Published { get; set; }
        public int ReadingMinutes { get; set; }
    }
}
