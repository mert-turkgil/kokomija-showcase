using Kokomija.Data;
using Kokomija.Entity;
using Kokomija.Middleware;
using Kokomija.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Tests;

/// <summary>
/// What shop pages keep in memory (ICatalogueCache) is read again after any save that changes the catalogue, and not after an
/// order that only moves stock; and static files go out as the copies publishing compressed only to browsers that take them.
/// </summary>
public sealed class CatalogueCacheTests
{
    [Fact]
    public async Task A_kept_value_is_read_again_only_after_a_change()
    {
        var cache = new CatalogueCache(new MemoryCache(new MemoryCacheOptions()));
        var reads = 0;
        Task<string> Load() => Task.FromResult($"read {++reads}");

        Assert.Equal("read 1", await cache.GetAsync("menu", Load));
        Assert.Equal("read 1", await cache.GetAsync("menu", Load));
        cache.Changed();
        Assert.Equal("read 2", await cache.GetAsync("menu", Load));
    }

    [Fact]
    public async Task Saving_the_catalogue_moves_the_version_on_but_an_order_moving_stock_does_not()
    {
        var cache = new CatalogueCache(new MemoryCache(new MemoryCacheOptions()));
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(new CatalogueChangeInterceptor(cache))
            .Options;

        await using var db = new ApplicationDbContext(options);
        var version = cache.Version;

        var product = new Product { Name = "Majtki", Price = 39.99m, IsActive = true };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        Assert.True(cache.Version > version, "a new product shows on the next visit");

        var variant = new ProductVariant { ProductId = product.Id, SKU = "KK1-M", Price = 39.99m, StockQuantity = 10 };
        db.ProductVariants.Add(variant);
        await db.SaveChangesAsync();
        version = cache.Version;

        // An order: only the stock (and its time) changes
        variant.StockQuantity = 9;
        variant.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        Assert.Equal(version, cache.Version);

        // Staff switch a variant off: the listing's sizes and colours change
        variant.IsActive = false;
        await db.SaveChangesAsync();
        Assert.True(cache.Version > version);

        // Something the catalogue doesn't hold
        version = cache.Version;
        db.SiteClosures.Add(new SiteClosure { Reason = "test", ClosedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal(version, cache.Version);
    }

    [Theory]
    [InlineData("gzip, deflate, br", "br", true)]
    [InlineData("gzip, deflate, br", "gzip", true)]
    [InlineData("br;q=0, gzip", "br", false)]
    [InlineData("BR;q=0.8", "br", true)]
    [InlineData("deflate", "br", false)]
    [InlineData("", "gzip", false)]
    public void An_encoding_is_used_only_when_the_browser_takes_it(string header, string encoding, bool accepted) =>
        Assert.Equal(accepted, PrecompressedStaticFiles.Accepts(header, encoding));

    [Theory]
    [InlineData("/css/shop.css.br", "text/css")]
    [InlineData("/js/kk.js.gz", "text/javascript")]
    [InlineData("/css/shop.css", "text/css")]
    [InlineData("/downloads/archive.tar.gz", "application/x-gzip")]
    public void A_compressed_copy_keeps_its_file_type(string path, string expected)
    {
        Assert.True(new PrecompressedStaticFiles.ContentTypes().TryGetContentType(path, out var type));
        Assert.Equal(expected, type);
    }
}
