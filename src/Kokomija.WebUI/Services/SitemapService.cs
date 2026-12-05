using Kokomija.Data.Abstract;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Services;

/// <summary>
/// The public pages of the shop for sitemap.xml: the fixed pages, every category, every product a guest can open and
/// every published article, each with its photos that exist on disk. Kept for an hour, so a crawler asking again costs
/// nothing; a new product is in it within the hour, with nothing for staff to do.
/// </summary>
public interface ISitemapService
{
    Task<IReadOnlyList<SitemapPage>> PagesAsync();
}

public class SitemapService : ISitemapService
{
    private const string CacheKey = "sitemap-pages";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMemoryCache _cache;
    private readonly IPhotoCatalog _photos;

    public SitemapService(IUnitOfWork unitOfWork, IMemoryCache cache, IPhotoCatalog photos)
    {
        _unitOfWork = unitOfWork;
        _cache = cache;
        _photos = photos;
    }

    // Photos that can be opened: a stored path whose file is missing is left out
    private IReadOnlyList<string> Photos(IEnumerable<string?> urls) => urls
        .Select(url => _photos.Existing(url))
        .Where(url => url != null && url.StartsWith('/'))
        .Select(url => url!)
        .Take(SitemapXml.ImagesPerPage)
        .ToList();

    public async Task<IReadOnlyList<SitemapPage>> PagesAsync()
    {
        if (_cache.TryGetValue(CacheKey, out IReadOnlyList<SitemapPage>? cached) && cached != null)
            return cached;

        var pages = new List<SitemapPage>
        {
            new("/pl/strona-glowna", "/en/home"),
            new("/pl/produkty", "/en/products"),
            new("/pl/blog", "/en/blog"),
            new("/pl/faq", "/en/faq"),
            new("/pl/kontakt", "/en/contact"),
            new("/pl/odstapienie-od-umowy", "/en/withdrawal"),
            new("/pl/polityka-prywatnosci", "/en/privacy-policy"),
        };

        var categories = await _unitOfWork.Categories.Query()
            .Where(c => c.IsActive && !c.IsDeleted)
            .OrderBy(c => c.Id)
            .Select(c => new { c.Slug, c.UpdatedAt, c.ImageUrl })
            .ToListAsync();
        pages.AddRange(categories.Where(c => !string.IsNullOrWhiteSpace(c.Slug)).Select(c => new SitemapPage(
            $"/pl/kategoria/{Uri.EscapeDataString(c.Slug)}", $"/en/category/{Uri.EscapeDataString(c.Slug)}", c.UpdatedAt,
            Photos(new[] { c.ImageUrl }))));

        // What a guest can open: active, and not for business customers only
        var products = await _unitOfWork.Products.Query()
            .Where(p => p.IsActive && !p.IsBusinessOnly)
            .OrderBy(p => p.Id)
            .Select(p => new
            {
                p.Slug,
                Changed = p.UpdatedAt ?? p.CreatedAt,
                Slugs = p.Translations.Select(t => new { t.CultureCode, t.Slug }).ToList(),
                Images = p.Images.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder).Select(i => i.ImageUrl).ToList(),
            })
            .ToListAsync();
        foreach (var product in products)
        {
            var pl = product.Slugs.FirstOrDefault(s => s.CultureCode.StartsWith("pl"))?.Slug ?? product.Slug;
            var en = product.Slugs.FirstOrDefault(s => s.CultureCode.StartsWith("en"))?.Slug ?? product.Slug;
            if (string.IsNullOrWhiteSpace(pl) || string.IsNullOrWhiteSpace(en))
                continue;
            pages.Add(new SitemapPage($"/pl/produkt/{Uri.EscapeDataString(pl)}", $"/en/product/{Uri.EscapeDataString(en)}", product.Changed,
                Photos(product.Images)));
        }

        var articles = await _unitOfWork.Blogs.Query()
            .Where(b => b.IsPublished && !b.IsDeleted)
            .OrderBy(b => b.Id)
            .Select(b => new
            {
                b.UpdatedAt,
                b.FeaturedImage,
                Slugs = b.Translations!.Select(t => new { t.CultureCode, t.Slug }).ToList(),
            })
            .ToListAsync();
        foreach (var article in articles)
        {
            // An article written in one language only has one address: it is listed where it exists
            var pl = article.Slugs.FirstOrDefault(s => s.CultureCode.StartsWith("pl"))?.Slug;
            var en = article.Slugs.FirstOrDefault(s => s.CultureCode.StartsWith("en"))?.Slug;
            if (string.IsNullOrWhiteSpace(pl) || string.IsNullOrWhiteSpace(en))
                continue;
            pages.Add(new SitemapPage($"/pl/artykul/{Uri.EscapeDataString(pl)}", $"/en/blog/{Uri.EscapeDataString(en)}", article.UpdatedAt,
                Photos(new[] { article.FeaturedImage })));
        }

        _cache.Set(CacheKey, (IReadOnlyList<SitemapPage>)pages, TimeSpan.FromHours(1));
        return pages;
    }
}
