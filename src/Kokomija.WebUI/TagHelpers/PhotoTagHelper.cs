using Kokomija.Services;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Kokomija.TagHelpers
{
    /// <summary>
    /// A photo kept under wwwroot/img, on a page: <c>&lt;img kk-photo="@url" sizes="(min-width: 992px) 50vw, 100vw" alt="…" /&gt;</c>.
    /// It writes the address with a version (so the browser keeps it a year), the pixel size when the tag gives none (so nothing
    /// moves while it loads), and, once the photo's WebP sizes exist (PhotoSizes), a &lt;picture&gt; around it, so each browser
    /// downloads the size the layout needs. <c>sizes</c> says how wide the photo shows; without it the photo is taken as wide as
    /// the screen. With <c>kk-later</c> the addresses wait in data attributes until a script asks for them (a card's second photo,
    /// on the first hover). A photo that isn't there writes nothing. Every new page photo goes through here.
    /// </summary>
    [HtmlTargetElement("img", Attributes = PhotoAttribute)]
    public sealed class PhotoTagHelper : TagHelper
    {
        private const string PhotoAttribute = "kk-photo";

        private readonly IPhotoCatalog _photos;

        public PhotoTagHelper(IPhotoCatalog photos) => _photos = photos;

        /// <summary>The stored address (/img/…); an outside address (https://…) is written as it is.</summary>
        [HtmlAttributeName(PhotoAttribute)]
        public string? Photo { get; set; }

        /// <summary>Leave the photo unloaded until a script copies data-kk-src / data-kk-srcset into place.</summary>
        [HtmlAttributeName("kk-later")]
        public bool Later { get; set; }

        public override void Process(TagHelperContext context, TagHelperOutput output)
        {
            var photo = _photos.Find(Photo);
            if (photo == null)
            {
                output.SuppressOutput();
                return;
            }

            output.Attributes.SetAttribute(Later ? "data-kk-src" : "src", photo.Url);
            if (photo.Width > 0 && !output.Attributes.ContainsName("width") && !output.Attributes.ContainsName("height"))
            {
                output.Attributes.SetAttribute("width", photo.Width);
                output.Attributes.SetAttribute("height", photo.Height);
            }

            var sizes = output.Attributes.TryGetAttribute("sizes", out var given) ? given.Value?.ToString() : null;
            output.Attributes.RemoveAll("sizes");

            var srcset = photo.SrcSet;
            if (srcset == null)
                return;

            var source = new TagBuilder("source") { TagRenderMode = TagRenderMode.StartTag };
            source.Attributes["type"] = "image/webp";
            source.Attributes[Later ? "data-kk-srcset" : "srcset"] = srcset;
            source.Attributes["sizes"] = string.IsNullOrWhiteSpace(sizes) ? "100vw" : sizes;

            output.PreElement.AppendHtml("<picture class=\"kk-photo\">");
            output.PreElement.AppendHtml(source);
            output.PostElement.AppendHtml("</picture>");
        }
    }
}
