using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Localization;

namespace Kokomija.Services;

/// <summary>
/// The language of a /pl/… or /en/… address is the language of the whole page. Runs before the cookie and the
/// browser language, so resx text, product names and links all agree (before this, the prefix only changed the
/// thread culture and a page could come out half Polish, half English).
/// </summary>
public class UrlCultureProvider : RequestCultureProvider
{
    public override Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        // An error page re-executed at /Home/Status/404 speaks the language of the address that failed (/en/…)
        var path = httpContext.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath ?? httpContext.Request.Path.Value;
        var culture = SiteLanguages.FromPath(path);
        return Task.FromResult(culture == null ? null : new ProviderCultureResult(culture, culture));
    }
}

/// <summary>The shop's two languages and their URL prefixes.</summary>
public static class SiteLanguages
{
    public const string Polish = "pl-PL";
    public const string English = "en-US";

    /// <summary>
    /// The language picked in the language switch (pl-PL / en-US), kept for a year. Only this choice redirects a
    /// /pl or /en address to the other language; the culture cookie alone just follows the pages visited.
    /// </summary>
    public const string ChoiceCookie = "kk_language";

    public static bool IsSupported([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? culture) => culture == Polish || culture == English;

    /// <summary>"pl" or "en": the URL prefix for a culture.</summary>
    public static string Prefix(string culture) => culture.StartsWith("pl", StringComparison.OrdinalIgnoreCase) ? "pl" : "en";

    /// <summary>The culture of a /pl or /en address, or null for an address without a language prefix.</summary>
    public static string? FromPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 3 || path[0] != '/')
            return null;
        if (path.Length > 3 && path[3] != '/')
            return null;

        return path.Substring(1, 2).ToLowerInvariant() switch
        {
            "pl" => Polish,
            "en" => English,
            _ => null
        };
    }
}
