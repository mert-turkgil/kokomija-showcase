using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Kokomija.Services
{
    /// <summary>
    /// The visitor's cookie choice on this device. Language and theme are not part of it: the visitor set those directly, so they
    /// are remembered regardless (UserChoiceService). Analytics and marketing are offered only once such a tag is configured: until
    /// then the banner says plainly that the shop doesn't track anyone.
    /// </summary>
    public interface ICookieConsentService
    {
        CookieChoice? Read(HttpContext context);
        void Write(HttpContext context, CookieChoice choice);

        /// <summary>A choice that's still good: no banner.</summary>
        bool HasDecided(HttpContext context);

        bool AnalyticsOffered { get; }
        bool MarketingOffered { get; }

        bool AnalyticsAllowed(HttpContext context);
        bool MarketingAllowed(HttpContext context);
    }

    public class CookieConsentService : ICookieConsentService
    {
        private const string CookieName = "kokomija_cookie_consent";

        private readonly IConfiguration _configuration;

        public CookieConsentService(IConfiguration configuration) => _configuration = configuration;

        public bool AnalyticsOffered => !string.IsNullOrWhiteSpace(_configuration["Analytics:MeasurementId"]);
        public bool MarketingOffered => !string.IsNullOrWhiteSpace(_configuration["Marketing:PixelId"]);

        public CookieChoice? Read(HttpContext context)
        {
            if (!context.Request.Cookies.TryGetValue(CookieName, out var json)) return null;
            try
            {
                return JsonSerializer.Deserialize<CookieChoice>(json);
            }
            catch (JsonException)
            {
                return null;  // an older format or a damaged cookie: ask again
            }
        }

        public void Write(HttpContext context, CookieChoice choice)
        {
            context.Response.Cookies.Append(CookieName, JsonSerializer.Serialize(choice), new CookieOptions
            {
                Expires = new DateTimeOffset(choice.DecidedAt, TimeSpan.Zero).Add(CookieChoice.LastsFor),
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                IsEssential = true,
                Path = "/"
            });
        }

        public bool HasDecided(HttpContext context) => Read(context)?.IsCurrent(DateTime.UtcNow) == true;

        public bool AnalyticsAllowed(HttpContext context) => AnalyticsOffered && Read(context) is { Analytics: true } choice && choice.IsCurrent(DateTime.UtcNow);

        public bool MarketingAllowed(HttpContext context) => MarketingOffered && Read(context) is { Marketing: true } choice && choice.IsCurrent(DateTime.UtcNow);
    }
}
