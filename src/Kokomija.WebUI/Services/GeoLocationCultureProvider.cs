using Microsoft.AspNetCore.Localization;
using System.Globalization;

namespace Kokomija.Services;

/// <summary>
/// The language for a visitor with no culture cookie yet, from the browser's languages (BrowserLanguage.Pick).
/// </summary>
public class GeoLocationCultureProvider : RequestCultureProvider
{
    
    public override Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        // First check if user already has a culture cookie set (they made a choice)
        var cultureCookie = httpContext.Request.Cookies[CookieRequestCultureProvider.DefaultCookieName];
        if (!string.IsNullOrEmpty(cultureCookie))
        {
            // User already has a preference, don't override
            return Task.FromResult<ProviderCultureResult?>(null);
        }
        
        // The browser's languages decide; a visitor that names none (a search engine) gets the shop's own, Polish
        var culture = BrowserLanguage.Pick(httpContext.Request.Headers.AcceptLanguage.ToString());
        return Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(culture, culture));
    }
}
