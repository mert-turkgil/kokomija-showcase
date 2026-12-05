using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services;

/// <summary>
/// The same page in the other language: /pl/faq ↔ /en/faq, /pl/produkt/{slug} ↔ /en/product/{slug} with the
/// product's slug in that language, /pl/artykul/{slug} ↔ /en/blog/{slug}. Used by the language switch and by
/// LocalizedUrlMiddleware to keep a shopper on the language they chose.
/// </summary>
public interface ILanguageUrlService
{
    /// <summary>
    /// The address of the same page in <paramref name="culture"/> (query string kept), or null when the address has
    /// no /pl or /en prefix (those pages take the language from the cookie and need no new address).
    /// </summary>
    Task<string?> TranslateAsync(string url, string culture);
}

public class LanguageUrlService : ILanguageUrlService
{
    // Pages with a fixed address in each language (Program.cs routes and the [Route] attributes)
    private static readonly (string Pl, string En)[] Pages =
    {
        ("strona-glowna", "home"),
        ("logowanie", "login"),
        ("rejestracja", "sign-up"),
        ("produkty", "products"),
        ("promocje", "sale"),
        ("kategoria", "category"),
        ("faq", "faq"),
        ("kontakt", "contact"),
        ("odstapienie-od-umowy", "withdrawal"),
        ("blog", "blog"),
        ("polityka-prywatnosci", "privacy-policy"),
        ("w-trakcie-konserwacji", "in-maintenance"),
    };

    private static readonly string[] ProductSegments = { "produkt", "product" };
    private static readonly string[] BlogPostSegments = { "artykul", "blog" };

    private readonly IUnitOfWork _unitOfWork;

    public LanguageUrlService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<string?> TranslateAsync(string url, string culture)
    {
        var queryStart = url.IndexOfAny(new[] { '?', '#' });
        var path = queryStart < 0 ? url : url[..queryStart];
        var query = queryStart < 0 ? string.Empty : url[queryStart..];

        if (SiteLanguages.FromPath(path) == null)
            return null;

        var toPolish = SiteLanguages.Prefix(culture) == "pl";
        var prefix = toPolish ? "pl" : "en";
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        string Home() => toPolish ? "/pl/strona-glowna" : "/en/home";

        if (segments.Length < 2)
            return Home() + query;

        var section = segments[1].ToLowerInvariant();

        if (segments.Length == 3 && ProductSegments.Contains(section))
        {
            var slug = await ProductSlugAsync(Uri.UnescapeDataString(segments[2]), culture);
            return slug == null
                ? $"/{prefix}/{(toPolish ? "produkty" : "products")}"
                : $"/{prefix}/{(toPolish ? "produkt" : "product")}/{Uri.EscapeDataString(slug)}";
        }

        if (segments.Length == 3 && BlogPostSegments.Contains(section))
        {
            var slug = await BlogSlugAsync(Uri.UnescapeDataString(segments[2]), culture);
            return slug == null
                ? $"/{prefix}/blog"
                : $"/{prefix}/{(toPolish ? "artykul" : "blog")}/{Uri.EscapeDataString(slug)}";
        }

        foreach (var (pl, en) in Pages)
        {
            if (section == pl || section == en)
            {
                var rest = segments.Length > 2 ? "/" + string.Join('/', segments[2..]) : string.Empty;
                return $"/{prefix}/{(toPolish ? pl : en)}{rest}{query}";
            }
        }

        return Home() + query;
    }

    // The product's slug in the target language, from any of its slugs; null when the product is gone
    private async Task<string?> ProductSlugAsync(string slug, string culture)
    {
        var productId = (await _unitOfWork.Repository<ProductTranslation>().FindAsync(t => t.Slug == slug))
            .Select(t => (int?)t.ProductId).FirstOrDefault()
            ?? (await _unitOfWork.Products.FindAsync(p => p.Slug == slug)).Select(p => (int?)p.Id).FirstOrDefault();
        if (productId == null)
            return null;

        var language = SiteLanguages.Prefix(culture);
        var translated = (await _unitOfWork.Repository<ProductTranslation>().FindAsync(t => t.ProductId == productId))
            .FirstOrDefault(t => t.CultureCode.StartsWith(language, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(t.Slug));
        return translated?.Slug ?? (await _unitOfWork.Products.GetByIdAsync(productId.Value))?.Slug ?? slug;
    }

    // The article's slug in the target language; null when it has no translation in that language
    private async Task<string?> BlogSlugAsync(string slug, string culture)
    {
        var blogId = (await _unitOfWork.Repository<BlogTranslation>().FindAsync(t => t.Slug == slug))
            .Select(t => (int?)t.BlogId).FirstOrDefault();
        if (blogId == null)
            return null;

        return (await _unitOfWork.Repository<BlogTranslation>().FindAsync(t => t.BlogId == blogId && t.CultureCode == culture))
            .Select(t => t.Slug).FirstOrDefault(s => !string.IsNullOrEmpty(s));
    }
}
