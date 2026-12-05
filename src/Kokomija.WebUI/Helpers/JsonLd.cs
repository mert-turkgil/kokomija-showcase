using Kokomija.Services;
using Microsoft.AspNetCore.Html;

namespace Kokomija
{
    /// <summary>
    /// One way to write structured data for search engines: <c>@JsonLd.Script(data)</c> in a view's Meta section. Empty
    /// fields are left out at any depth and &lt;, &gt;, &amp; are escaped (ShopStructuredData.ToJson), so shop text can
    /// never close the script element. Written as raw HTML, so the type stays "application/ld+json" (a tag-helper pass
    /// encoded the "+").
    /// </summary>
    public static class JsonLd
    {
        public static IHtmlContent Script(object? data) => data == null
            ? HtmlString.Empty
            : new HtmlString("<script type=\"application/ld+json\">" + ShopStructuredData.ToJson(data) + "</script>");
    }
}
