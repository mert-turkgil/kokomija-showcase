using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// "Skanuj kod" and the product search: a barcode, a SKU from a label, one of the shop's printed QR codes or a product address finds
/// its product; anything else is plain text, and another site's address never counts as ours.
/// </summary>
public class ProductCodesTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;

    public ProductCodesTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        _unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());

        _db.Categories.Add(new Category { Id = 7, Name = "Damskie", Slug = "damskie" });
        _db.Products.Add(new Product { Id = 1, Name = "Majtki pojedyncze", Slug = "majtki-pojedyncze", Price = 9.95m, IsActive = true, EanCode = "5901234123457" });
        _db.Products.Add(new Product { Id = 2, Name = "Majtki 3 pak", Slug = "majtki-3-pak", Price = 27m, IsActive = true });
        _db.Products.Add(new Product { Id = 3, Name = "Skarpety", Slug = "skarpety", Price = 15m, IsActive = false });
        _db.ProductVariants.Add(new ProductVariant { Id = 20, ProductId = 2, SKU = "BRIEFS-3-C1-S2", EanCode = "4006381333931", Price = 27m });
        _db.ProductVariants.Add(new ProductVariant { Id = 21, ProductId = 2, SKU = "BRIEFS-3-C1-S3", EanCode = "0012345678905", Price = 27m });
        _db.ProductTranslations.Add(new ProductTranslation { Id = 30, ProductId = 3, CultureCode = "en-US", Name = "Socks", Description = "", Slug = "socks" });
        _db.Set<QrLink>().Add(new QrLink { Id = 40, Code = "AB12", Label = "Majtki na stoisku", ProductId = 2 });
        _db.Set<QrLink>().Add(new QrLink { Id = 41, Code = "CAT1", Label = "Damskie", CategoryId = 7 });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    // ---------- What a code is ----------

    [Theory]
    [InlineData("5901234123457", ProductCodeKind.Barcode, "5901234123457")]
    [InlineData(" 590 1234 123457 ", ProductCodeKind.Barcode, "5901234123457")]
    [InlineData("12345670", ProductCodeKind.Barcode, "12345670")]
    [InlineData("https://kokomija.com/r/AB12", ProductCodeKind.PrintedCode, "AB12")]
    [InlineData("/r/AB12", ProductCodeKind.PrintedCode, "AB12")]
    [InlineData("https://www.kokomija.com/pl/produkt/majtki-3-pak?size=M", ProductCodeKind.ProductAddress, "majtki-3-pak")]
    [InlineData("https://kokomija.com/en/product/socks", ProductCodeKind.ProductAddress, "socks")]
    [InlineData("https://kokomija.com/Product/Details/2", ProductCodeKind.ProductNumber, "2")]
    [InlineData("/Product/Details?id=3", ProductCodeKind.ProductNumber, "3")]
    [InlineData("BRIEFS-3-C1-S2", ProductCodeKind.Text, "BRIEFS-3-C1-S2")]
    [InlineData("majtki", ProductCodeKind.Text, "majtki")]
    [InlineData("12345", ProductCodeKind.Text, "12345")]
    [InlineData("   ", ProductCodeKind.None, "")]
    public void A_code_is_read_for_what_it_is(string text, ProductCodeKind kind, string value)
    {
        var code = ProductCodes.Read(text);
        Assert.Equal(kind, code.Kind);
        Assert.Equal(value, code.Value);
    }

    [Fact]
    public void Another_site_s_address_is_only_text_but_the_shop_s_own_host_counts()
    {
        Assert.Equal(ProductCodeKind.Text, ProductCodes.Read("https://evil.example/r/AB12").Kind);
        Assert.Equal(ProductCodeKind.Text, ProductCodes.Read("https://kokomija.com.evil.example/r/AB12").Kind);
        Assert.Equal(ProductCodeKind.PrintedCode, ProductCodes.Read("https://shop.test/r/AB12", ownHost: "shop.test").Kind);
    }

    [Fact]
    public void A_upc_and_its_ean_with_a_leading_zero_are_the_same_goods()
    {
        Assert.Equal(new[] { "012345678905", "0012345678905" }, ProductCodes.Read("012345678905").Barcodes);
        Assert.Equal(new[] { "0012345678905", "012345678905" }, ProductCodes.Read("0012345678905").Barcodes);
        Assert.Equal(new[] { "5901234123457" }, ProductCodes.Read("5901234123457").Barcodes);
    }

    // ---------- What it finds ----------

    private Task<CodeSearch> Find(string text) => new ProductCodeFinder(_unitOfWork).FindAsync(text);

    [Fact]
    public async Task A_pack_s_barcode_finds_its_product()
    {
        var found = await Find("5901234123457");
        Assert.Equal(1, Assert.Single(found.Products).ProductId);
    }

    [Fact]
    public async Task A_size_and_colour_s_barcode_finds_its_product_and_names_the_sku()
    {
        var found = Assert.Single((await Find("4006381333931")).Products);
        Assert.Equal(2, found.ProductId);
        Assert.Equal("BRIEFS-3-C1-S2", found.Detail);
    }

    [Fact]
    public async Task A_scanner_that_reads_the_upc_finds_the_ean_stored_with_its_zero()
    {
        Assert.Equal(2, Assert.Single((await Find("012345678905")).Products).ProductId);
    }

    [Fact]
    public async Task The_sku_from_a_label_finds_its_product()
    {
        Assert.Equal(2, Assert.Single((await Find("BRIEFS-3-C1-S3")).Products).ProductId);
    }

    [Fact]
    public async Task A_printed_qr_code_finds_the_product_it_leads_to()
    {
        Assert.Equal(2, Assert.Single((await Find("https://kokomija.com/r/AB12")).Products).ProductId);
    }

    [Fact]
    public async Task A_printed_code_for_a_category_names_the_category_and_finds_no_product()
    {
        var found = await Find("https://kokomija.com/r/CAT1");
        Assert.Empty(found.Products);
        Assert.Equal("Damskie", found.Category);
    }

    [Fact]
    public async Task A_product_address_finds_the_product_even_when_it_is_hidden()
    {
        var found = Assert.Single((await Find("https://kokomija.com/en/product/socks")).Products);
        Assert.Equal(3, found.ProductId);
        Assert.False(found.IsActive);
        Assert.Equal(1, Assert.Single((await Find("https://kokomija.com/pl/produkt/majtki-pojedyncze")).Products).ProductId);
    }

    [Fact]
    public async Task Words_an_unknown_code_or_a_missing_number_find_nothing()
    {
        Assert.Empty((await Find("majtki")).Products);
        Assert.Empty((await Find("5900000000000")).Products);
        Assert.Empty((await Find("https://kokomija.com/Product/Details/99")).Products);
        Assert.Empty((await Find("https://evil.example/r/AB12")).Products);
    }
}
