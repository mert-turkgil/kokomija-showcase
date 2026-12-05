using System.Globalization;
using System.Net;
using System.Text;
using Kokomija.Entity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace Kokomija.Services
{
    /// <summary>One thing shown in a notice e-mail: a product, a coupon, an article. Plain text; the builder encodes it.</summary>
    public record NoticeItem(string Title, string? Url, IReadOnlyList<string> Lines, string? ImageUrl = null);

    /// <summary>
    /// The shop's notice e-mail (Views/EmailTemplates/Notice_{PL,EN}.html): wishlist alerts, newsletter announcements and
    /// the newsletter's own confirmation and welcome. Everything shown is encoded here; the template holds only the frame.
    /// </summary>
    public class NoticeMail
    {
        public string Language { get; init; } = "pl";
        public string Title { get; init; } = string.Empty;
        public string Intro { get; init; } = string.Empty;
        public IReadOnlyList<NoticeItem> Items { get; init; } = Array.Empty<NoticeItem>();
        /// <summary>A photo across the message (an announced product's or article's), an absolute address.</summary>
        public string? ImageUrl { get; init; }
        public string? ButtonText { get; init; }
        public string? ButtonUrl { get; init; }
        /// <summary>Why the person gets this, shown small under the message.</summary>
        public string Reason { get; init; } = string.Empty;
        /// <summary>The way out: the link's words and address. Every marketing message has one.</summary>
        public string? LeaveText { get; init; }
        public string? LeaveUrl { get; init; }

        public string Render(string template, string baseUrl)
        {
            var blocks = new StringBuilder();
            if (!string.IsNullOrEmpty(ImageUrl))
                blocks.Append($"<p style=\"margin:0 0 20px;\"><img src=\"{Attr(ImageUrl)}\" alt=\"\" width=\"504\" style=\"display:block;width:100%;max-width:504px;height:auto;border-radius:10px;border:0;\"></p>");
            foreach (var item in Items)
                blocks.Append(Block(item));

            var button = string.IsNullOrEmpty(ButtonUrl) || string.IsNullOrEmpty(ButtonText) ? string.Empty
                : $"<p style=\"margin:24px 0 0;\"><a href=\"{Attr(ButtonUrl)}\" style=\"display:inline-block;padding:12px 24px;background-color:#2C5F7E;color:#FFFFFF;border-radius:999px;text-decoration:none;font-weight:bold;\">{Html(ButtonText)}</a></p>";

            var reason = $"<p style=\"margin:0;\">{Html(Reason)}</p>";
            if (!string.IsNullOrEmpty(LeaveUrl) && !string.IsNullOrEmpty(LeaveText))
                reason += $"<p style=\"margin:8px 0 0;\"><a href=\"{Attr(LeaveUrl)}\" style=\"color:#2C5F7E;\">{Html(LeaveText)}</a></p>";

            return template
                .Replace("{{TITLE}}", Html(Title))
                .Replace("{{PREHEADER}}", Html(Intro))
                .Replace("{{INTRO}}", Html(Intro))
                .Replace("{{BLOCKS}}", blocks.ToString())
                .Replace("{{BUTTON}}", button)
                .Replace("{{REASON}}", reason)
                .Replace("{{WEBSITE_URL}}", Attr(baseUrl + "/" + Language))
                .Replace("{{LOGO_URL}}", Attr(baseUrl + "/img/brand/kokomija-logo.png"))
                .Replace("{{YEAR}}", DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture));
        }

        // A product or an article: a photo on the left when there is one, its name as a link, then its lines
        private static string Block(NoticeItem item)
        {
            var title = string.IsNullOrEmpty(item.Url)
                ? $"<strong style=\"font-size:16px;color:#15232D;\">{Html(item.Title)}</strong>"
                : $"<a href=\"{Attr(item.Url)}\" style=\"font-size:16px;font-weight:bold;color:#15232D;text-decoration:underline;\">{Html(item.Title)}</a>";
            var lines = string.Concat(item.Lines.Select(line => $"<p style=\"margin:6px 0 0;font-size:15px;line-height:1.5;color:#15232D;\">{Html(line)}</p>"));
            var photo = string.IsNullOrEmpty(item.ImageUrl) ? string.Empty
                : $"<td width=\"88\" style=\"width:88px;padding:0 16px 0 0;vertical-align:top;\"><img src=\"{Attr(item.ImageUrl)}\" alt=\"\" width=\"88\" style=\"display:block;width:88px;height:auto;border-radius:10px;border:0;\"></td>";
            return "<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"margin:0 0 16px;border-top:1px solid #DCE4E9;\">"
                + $"<tr>{photo}<td style=\"padding:16px 0 0;vertical-align:top;\">{title}{lines}</td></tr></table>";
        }

        private static string Html(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);
        private static string Attr(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

        /// <summary>"pl" or "en" from any language code; Polish unless it says English.</summary>
        public static string LanguageOf(params string?[] choices) =>
            choices.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ? "en" : "pl";

        public static CultureInfo CultureOf(string language) => CultureInfo.GetCultureInfo(language == "en" ? "en-US" : "pl-PL");

        /// <summary>Money as the shop writes it: "29,85 zł" and "100 zł" in Polish, "PLN 29.85" in English.</summary>
        public static string Money(decimal amount, string language)
        {
            var culture = CultureOf(language);
            var number = amount % 1 == 0 ? amount.ToString("N0", culture) : amount.ToString("N2", culture);
            return language == "en" ? $"PLN {number}" : $"{number} zł";
        }

        /// <summary>"−20% z kodem BF20, przy zamówieniu od 100 zł, do 30 listopada 2026": a coupon in one line.</summary>
        public static string CouponLine(Coupon coupon, string language, Func<string, string> text)
        {
            var value = coupon.DiscountType == "percentage"
                ? coupon.DiscountValue.ToString("0.##", CultureOf(language)) + "%"
                : Money(coupon.DiscountValue, language);
            var line = string.Format(text("Notice_CouponOff"), value, coupon.Code);
            if (coupon.MinimumOrderAmount is decimal minimum && minimum > 0)
                line += ", " + string.Format(text("Notice_CouponMin"), Money(minimum, language));
            if (coupon.ValidUntil is DateTime until)
                line += ", " + string.Format(text("Notice_CouponUntil"), until.ToString("d MMMM yyyy", CultureOf(language)));
            return line;
        }
    }

    /// <summary>The shop's addresses for e-mails, in either language (built without a request, from AppSettings:BaseUrl).</summary>
    public class ShopLinks
    {
        private readonly string _base;

        public ShopLinks(IConfiguration configuration)
        {
            _base = (configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
        }

        public string Base => _base;
        public string Absolute(string path) => path.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? path : _base + "/" + path.TrimStart('/');
        public string Product(string? slug, string language) => slug == null ? Products(language) : $"/{language}/{(language == "en" ? "product" : "produkt")}/{Uri.EscapeDataString(slug)}";
        public string Products(string language) => language == "en" ? "/en/products" : "/pl/produkty";
        public string Sale(string language) => language == "en" ? "/en/sale" : "/pl/promocje";
        public string Category(string slug, string language) => $"/{language}/{(language == "en" ? "category" : "kategoria")}/{Uri.EscapeDataString(slug)}";
        public string Article(string slug, string language) => $"/{language}/{(language == "en" ? "blog" : "artykul")}/{Uri.EscapeDataString(slug)}";
        public string Blog(string language) => $"/{language}/blog";
        public string Wishlist => "/Account/Wishlist";
    }

    /// <summary>
    /// The one-click way out of wishlist alerts, without a stored token: the account id, signed by the app's
    /// data-protection keys (kept beside the site, so links survive restarts and deploys).
    /// </summary>
    public class AlertLinks
    {
        private readonly IDataProtector _protector;

        public AlertLinks(IDataProtectionProvider protection)
        {
            _protector = protection.CreateProtector("Kokomija.WishlistAlerts.Off.v1");
        }

        public string Token(string userId) => Base64Url(_protector.Protect(Encoding.UTF8.GetBytes(userId)));

        public string? UserIdFrom(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            try
            {
                return Encoding.UTF8.GetString(_protector.Unprotect(FromBase64Url(token)));
            }
            catch (Exception)
            {
                return null;   // altered, cut, or from another site's keys
            }
        }

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromBase64Url(string text)
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
        }
    }
}
