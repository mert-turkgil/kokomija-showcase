using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace Kokomija.Services
{
    /// <summary>
    /// The last step of <see cref="SafeHtml.CleanArticle"/>: an article that is already safe is made to behave on the page.
    /// It runs on the server, so the article reads the same with scripts off and nothing jumps while it loads:
    /// the editor's video link becomes a player (YouTube and Vimeo, the two the content policy allows; any other
    /// address stays a link), a table gets the frame it scrolls in, photos load as the reader reaches them, and a
    /// pasted h1 becomes an h2, because the page's h1 is the article's title.
    /// </summary>
    internal static partial class ArticleDom
    {
        [GeneratedRegex(@"^https?://(?:www\.|m\.)?(?:youtube\.com/(?:watch\?(?:[^#]*&)?v=|embed/|shorts/|live/)|youtu\.be/)([A-Za-z0-9_-]{11})(?![A-Za-z0-9_-])", RegexOptions.IgnoreCase)]
        private static partial Regex YouTube();

        [GeneratedRegex(@"^https?://(?:www\.|player\.)?vimeo\.com/(?:video/)?(\d{6,12})(?!\d)", RegexOptions.IgnoreCase)]
        private static partial Regex Vimeo();

        public static void Finish(IHtmlDocument document)
        {
            var body = document.Body;
            if (body == null)
                return;

            // The editor writes <figure class="media"><oembed url="…"></oembed></figure>; older articles carry the address on the figure
            foreach (var video in body.QuerySelectorAll("oembed, figure[data-oembed-url]").ToList())
            {
                var address = video.GetAttribute("url") ?? video.GetAttribute("data-oembed-url");
                var frame = video.Closest("figure.media") ?? video;
                if (frame.Parent == null)
                    continue;   // its figure was replaced a moment ago

                var player = Player(document, address);
                if (player != null)
                    frame.Replace(player);
                else
                    frame.Remove();
            }

            foreach (var table in body.QuerySelectorAll("table").ToList())
            {
                if (table.ParentElement is { LocalName: "figure" } figure && figure.ClassList.Contains("table"))
                    continue;
                if (table.Closest("table") is { } outer && outer != table)
                    continue;   // a table inside a table scrolls with the outer one

                var scroller = document.CreateElement("figure");
                scroller.ClassName = "table";
                table.Replace(scroller);
                scroller.AppendChild(table);
            }

            foreach (var image in body.QuerySelectorAll("img"))
            {
                if (!image.HasAttribute("loading")) image.SetAttribute("loading", "lazy");
                if (!image.HasAttribute("decoding")) image.SetAttribute("decoding", "async");
                if (!image.HasAttribute("alt")) image.SetAttribute("alt", string.Empty);
            }

            foreach (var heading in body.QuerySelectorAll("h1").ToList())
            {
                var section = document.CreateElement("h2");
                foreach (var attribute in heading.Attributes.ToList())
                    section.SetAttribute(attribute.Name, attribute.Value);
                while (heading.FirstChild is { } child)
                    section.AppendChild(child);
                heading.Replace(section);
            }

            // A link that opens a new tab doesn't hand the new page a way back into this one
            foreach (var link in body.QuerySelectorAll("a[target='_blank']"))
                link.SetAttribute("rel", "noopener noreferrer");
        }

        private static IElement? Player(IHtmlDocument document, string? address)
        {
            address = address?.Trim();
            if (string.IsNullOrEmpty(address))
                return null;

            // The player's address is built here from the video's id alone; nothing else of what was typed is kept
            var (source, name) = YouTube().Match(address) is { Success: true } youTube
                ? ($"https://www.youtube-nocookie.com/embed/{youTube.Groups[1].Value}?rel=0", "YouTube")
                : Vimeo().Match(address) is { Success: true } vimeo
                    ? ($"https://player.vimeo.com/video/{vimeo.Groups[1].Value}?dnt=1", "Vimeo")
                    : (null, null);

            if (source == null)
            {
                if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                    return null;

                var paragraph = document.CreateElement("p");
                var link = document.CreateElement("a");
                link.ClassName = "article-video-link";
                link.SetAttribute("href", uri.AbsoluteUri);
                link.SetAttribute("target", "_blank");
                link.SetAttribute("rel", "noopener noreferrer");
                var icon = document.CreateElement("i");
                icon.ClassName = "fa-solid fa-circle-play";
                icon.SetAttribute("aria-hidden", "true");
                link.AppendChild(icon);
                link.AppendChild(document.CreateTextNode(uri.Host + uri.AbsolutePath.TrimEnd('/')));
                paragraph.AppendChild(link);
                return paragraph;
            }

            var holder = document.CreateElement("div");
            holder.ClassName = "article-video";
            var iframe = document.CreateElement("iframe");
            iframe.SetAttribute("src", source);
            iframe.SetAttribute("title", name);
            iframe.SetAttribute("loading", "lazy");
            iframe.SetAttribute("allow", "accelerometer; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share");
            iframe.SetAttribute("allowfullscreen", string.Empty);
            iframe.SetAttribute("referrerpolicy", "strict-origin-when-cross-origin");
            holder.AppendChild(iframe);
            return holder;
        }
    }
}
