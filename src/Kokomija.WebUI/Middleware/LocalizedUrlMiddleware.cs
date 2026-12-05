using Kokomija.Services;
using Microsoft.AspNetCore.Localization;

namespace Kokomija.Middleware;

/// <summary>
/// Middleware that redirects users to localized URLs on first visit
/// and ensures culture consistency across page navigation
/// </summary>
public class LocalizedUrlMiddleware
{
    private readonly RequestDelegate _next;
    
    // Pages that have localized routes
    private static readonly Dictionary<string, Dictionary<string, string>> LocalizedRoutes = new()
    {
        { "/", new Dictionary<string, string> 
            { 
                { "pl", "/pl/strona-glowna" }, 
                { "en", "/en/home" }, 
            } 
        },
        { "/home", new Dictionary<string, string> 
            { 
                { "pl", "/pl/strona-glowna" }, 
                { "en", "/en/home" }, 
            } 
        },
        { "/home/index", new Dictionary<string, string> 
            { 
                { "pl", "/pl/strona-glowna" }, 
                { "en", "/en/home" }, 
            } 
        },
        { "/account/login", new Dictionary<string, string> 
            { 
                { "pl", "/pl/logowanie" }, 
                { "en", "/en/login" }, 
            } 
        },
        { "/account/register", new Dictionary<string, string> 
            { 
                { "pl", "/pl/rejestracja" }, 
                { "en", "/en/sign-up" }, 
            } 
        },
        { "/product/index", new Dictionary<string, string> 
            { 
                { "pl", "/pl/produkty" }, 
                { "en", "/en/products" }, 
            } 
        },
        { "/product", new Dictionary<string, string> 
            { 
                { "pl", "/pl/produkty" }, 
                { "en", "/en/products" }, 
            } 
        },
        { "/product/sale", new Dictionary<string, string>
            {
                { "pl", "/pl/promocje" },
                { "en", "/en/sale" },
            }
        },
        { "/home/faq", new Dictionary<string, string> 
            { 
                { "pl", "/pl/faq" }, 
                { "en", "/en/faq" }
            } 
        },
        { "/withdrawal", new Dictionary<string, string>
            {
                { "pl", "/pl/odstapienie-od-umowy" },
                { "en", "/en/withdrawal" }
            }
        },
        { "/home/contact", new Dictionary<string, string> 
            { 
                { "pl", "/pl/kontakt" }, 
                { "en", "/en/contact" }
            } 
        },
        { "/blog", new Dictionary<string, string> 
            { 
                { "pl", "/pl/blog" }, 
                { "en", "/en/blog" }
            } 
        },
        { "/blog/index", new Dictionary<string, string> 
            { 
                { "pl", "/pl/blog" }, 
                { "en", "/en/blog" }
            } 
        }
    };

    public LocalizedUrlMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value?.ToLowerInvariant() ?? "/";
        var method = context.Request.Method;
        
        // A /pl/ or /en/ address: UrlCultureProvider has already set the page's language from it. A shopper who
        // picked the other language in the language switch is sent to the same page in that language, so the
        // choice sticks like the theme does, even through an old bookmark or a shared link. Without a choice, the
        // language follows the page, and pages without a prefix (the cart) match it.
        var urlCulture = GetCultureFromUrl(path);
        if (urlCulture != null)
        {
            if (method == "GET" && await RedirectToChosenLanguageAsync(context, urlCulture))
                return;

            FollowPageLanguage(context, urlCulture);
            await _next(context);
            return;
        }
        
        // Skip for non-GET requests, static files, API calls
        if (method != "GET" || ShouldSkip(path))
        {
            await _next(context);
            return;
        }
        
        // Get the current culture
        var culture = GetCurrentCulture(context);
        
        // Set culture cookie if not already set (remembers the auto-detected language)
        EnsureCultureCookie(context, culture);
        
        // Check if we need to redirect to a localized URL
        var localizedUrl = GetLocalizedUrl(path, culture);

        // The bare address shows the home page in the visitor's language at once: a redirect is a round trip a phone pays
        // before anything appears (0.6–0.8 s in PageSpeed). The page's canonical tag names its language address
        // (/pl/strona-glowna, /en/home), so that is the one search engines index.
        if (path == "/" && localizedUrl != null)
        {
            context.Request.Path = localizedUrl;
            await _next(context);
            return;
        }

        if (localizedUrl != null && !path.Equals(localizedUrl, StringComparison.OrdinalIgnoreCase))
        {
            // Preserve query string
            var queryString = context.Request.QueryString.Value;
            var redirectUrl = localizedUrl + queryString;
            
            context.Response.Redirect(redirectUrl, permanent: false);
            return;
        }
        
        await _next(context);
    }
    
    private string? GetCultureFromUrl(string path)
    {
        var culture = SiteLanguages.FromPath(path);
        return culture == null ? null : SiteLanguages.Prefix(culture);
    }
    
    // The chosen language from the cookie, when it differs from the address: redirect to the translated address
    private static async Task<bool> RedirectToChosenLanguageAsync(HttpContext context, string urlCulture)
    {
        var chosen = context.Request.Cookies[SiteLanguages.ChoiceCookie];
        if (!SiteLanguages.IsSupported(chosen) || SiteLanguages.Prefix(chosen) == urlCulture)
            return false;

        // Only page loads: not fetch/XHR calls or anything a script asked for as JSON
        if (context.Request.Headers.XRequestedWith == "XMLHttpRequest" ||
            !context.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
            return false;

        var languageUrls = context.RequestServices.GetRequiredService<ILanguageUrlService>();
        var target = await languageUrls.TranslateAsync(context.Request.Path.Value + context.Request.QueryString.Value, chosen);
        if (target == null)
            return false;

        context.Response.Redirect(target, permanent: false);
        return true;
    }

    // The culture cookie follows the last /pl or /en page, so pages without a prefix (the cart, the account) show
    // the same language
    private static void FollowPageLanguage(HttpContext context, string culture)
    {
        var value = CookieRequestCultureProvider.MakeCookieValue(
            new RequestCulture(culture == "pl" ? SiteLanguages.Polish : SiteLanguages.English));
        if (context.Request.Cookies[CookieRequestCultureProvider.DefaultCookieName] == value)
            return;

        context.Response.Cookies.Append(
            CookieRequestCultureProvider.DefaultCookieName,
            value,
            new CookieOptions
            {
                Expires = DateTimeOffset.UtcNow.AddYears(1),
                IsEssential = true,
                Path = "/",
                HttpOnly = false,
                Secure = true,
                SameSite = SameSiteMode.Lax
            });
    }

    private void EnsureCultureCookie(HttpContext context, string culture)
    {
        var existingCookie = context.Request.Cookies[CookieRequestCultureProvider.DefaultCookieName];
        if (string.IsNullOrEmpty(existingCookie))
        {
            // Set the culture cookie so the choice is remembered
            var fullCulture = culture switch
            {
                "pl" => "pl-PL",
                _ => "en-US"
            };
            
            context.Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(fullCulture)),
                new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    IsEssential = true,
                    Path = "/",
                    HttpOnly = false,
                    Secure = true,
                    SameSite = SameSiteMode.Lax
                }
            );
        }
    }
    
    private bool ShouldSkip(string path)
    {
        // Skip static files
        if (path.StartsWith("/css") || path.StartsWith("/js") || path.StartsWith("/lib") ||
            path.StartsWith("/img") || path.StartsWith("/images") || path.StartsWith("/fonts") ||
            path.StartsWith("/_") || path.StartsWith("/favicon") || path.StartsWith("/robots") ||
            path.StartsWith("/sitemap") || path.Contains("."))
        {
            return true;
        }
        
        // Skip API endpoints
        if (path.StartsWith("/api"))
        {
            return true;
        }
        
        // Skip signin callbacks, external login callbacks, and email confirmation/reset
        if (path.StartsWith("/signin-") || path.StartsWith("/account/externallogi") ||
            path.StartsWith("/account/confirmemail") || path.StartsWith("/account/resetpassword"))
        {
            return true;
        }
        
        // Skip already localized URLs
        if (path.StartsWith("/pl/") || path.StartsWith("/en/"))
        {
            return true;
        }
        
        return false;
    }
    
    private string GetCurrentCulture(HttpContext context)
    {
        // First check cookie
        var cultureCookie = context.Request.Cookies[CookieRequestCultureProvider.DefaultCookieName];
        if (!string.IsNullOrEmpty(cultureCookie))
        {
            var parsed = CookieRequestCultureProvider.ParseCookieValue(cultureCookie);
            if (parsed != null)
            {
                return parsed.Cultures.FirstOrDefault().Value?.Split('-')[0] ?? "en";
            }
        }
        
        // No choice yet: the visitor's browser decides (BrowserLanguage.Pick), and a visitor that names no
        // language at all, as search engines don't, gets the shop's own: Polish
        return SiteLanguages.Prefix(BrowserLanguage.Pick(context.Request.Headers.AcceptLanguage.ToString()));
    }
    
    private string? GetLocalizedUrl(string path, string culture)
    {
        // Normalize path
        var normalizedPath = path.TrimEnd('/');
        if (string.IsNullOrEmpty(normalizedPath))
        {
            normalizedPath = "/";
        }
        
        // Check if this path has a localized version
        if (LocalizedRoutes.TryGetValue(normalizedPath, out var routes))
        {
            if (routes.TryGetValue(culture, out var localizedUrl))
            {
                return localizedUrl;
            }
        }
        
        return null;
    }
}

public static class LocalizedUrlMiddlewareExtensions
{
    public static IApplicationBuilder UseLocalizedUrls(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<LocalizedUrlMiddleware>();
    }
}
