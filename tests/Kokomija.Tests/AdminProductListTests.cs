using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// The panel's product list (Produkty) filters, counts and pages in the database. The name search uses SQL Server's accent-blind
/// collation, which the in-memory database can't run; it is checked against SQL Server on a local run.
/// </summary>
public class AdminProductListTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;

    public AdminProductListTests()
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

        _db.Categories.Add(new Category { Id = 1, Name = "Damskie", Slug = "damskie" });
        _db.Categories.Add(new Category { Id = 2, Name = "Majtki", Slug = "majtki", ParentCategoryId = 1 });
        _db.Categories.Add(new Category { Id = 3, Name = "Męskie", Slug = "meskie" });
        var day = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        // Product n was added on day n: the newest first unless stock is asked for
        Add(1, "Majtki pojedyncze", 2, active: true, stock: new[] { 0, 0 }, day.AddDays(1), ean: "5901234123457");
        Add(2, "Majtki 3 pak", 2, active: true, stock: new[] { 3, 4 }, day.AddDays(2));
        Add(3, "Body", 1, active: true, stock: new[] { 50 }, day.AddDays(3), business: true);
        Add(4, "Skarpety", 3, active: false, stock: new[] { 0 }, day.AddDays(4));
        Add(5, "Koszula", 3, active: true, stock: new[] { 12, 30 }, day.AddDays(5));
        _db.ProductImages.Add(new ProductImage { Id = 100, ProductId = 2, ImageUrl = "/img/products/b.jpg", DisplayOrder = 2 });
        _db.ProductImages.Add(new ProductImage { Id = 101, ProductId = 2, ImageUrl = "/img/products/a.jpg", DisplayOrder = 1 });
        _db.SaveChanges();
    }

    private void Add(int id, string name, int category, bool active, int[] stock, DateTime created, string? ean = null, bool business = false)
    {
        _db.Products.Add(new Product
        {
            Id = id, Name = name, Slug = "p" + id, Price = 10m * id, PackSize = 1, CategoryId = category, IsActive = active,
            IsBusinessOnly = business, EanCode = ean, CreatedAt = created
        });
        for (var i = 0; i < stock.Length; i++)
            _db.ProductVariants.Add(new ProductVariant { Id = id * 10 + i, ProductId = id, SKU = $"KK-{id}-{i}", StockQuantity = stock[i], Price = 10m * id });
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    private Task<AdminProductPage> List(string? search = null, string? type = null, bool? business = null, int? category = null,
        string? stock = null, bool? visible = null, int page = 1, int size = 25) =>
        _unitOfWork.Products.AdminListAsync(new AdminProductFilter(search, type, business, category, stock, visible, page, size, 10));

    private static int[] Ids(AdminProductPage page) => page.Rows.Select(r => r.Id).ToArray();

    [Fact]
    public async Task The_newest_come_first_with_their_stock_category_and_first_photo()
    {
        var page = await List();
        Assert.Equal(new[] { 5, 4, 3, 2, 1 }, Ids(page));
        Assert.Equal(5, page.Total);
        var two = page.Rows.Single(r => r.Id == 2);
        Assert.Equal(7, two.Stock);
        Assert.Equal("Majtki", two.CategoryName);
        Assert.Equal("Damskie", two.ParentCategoryName);
        Assert.Equal("/img/products/a.jpg", two.Photo);
        Assert.Null(page.Rows.Single(r => r.Id == 5).Photo);
    }

    [Fact]
    public async Task Shown_and_hidden_count_the_whole_catalogue_whatever_the_filter()
    {
        var page = await List(category: 3);
        Assert.Equal(4, page.Shown);
        Assert.Equal(1, page.Hidden);
    }

    [Fact]
    public async Task A_category_includes_its_subcategories()
    {
        Assert.Equal(new[] { 3, 2, 1 }, Ids(await List(category: 1)));
        Assert.Equal(new[] { 2, 1 }, Ids(await List(category: 2)));
    }

    [Fact]
    public async Task Shown_hidden_and_business_only_filter()
    {
        Assert.Equal(new[] { 4 }, Ids(await List(visible: false)));
        Assert.Equal(new[] { 5, 3, 2, 1 }, Ids(await List(visible: true)));
        Assert.Equal(new[] { 3 }, Ids(await List(business: true)));
    }

    [Fact]
    public async Task Out_of_stock_and_running_low_count_only_products_on_sale_fewest_first()
    {
        Assert.Equal(new[] { 1 }, Ids(await List(stock: "out")));
        Assert.Equal(new[] { 1, 2 }, Ids(await List(stock: "low")));
    }

    [Fact]
    public async Task Pages_hold_their_share_and_the_total_counts_them_all()
    {
        var second = await List(page: 2, size: 2);
        Assert.Equal(new[] { 3, 2 }, Ids(second));
        Assert.Equal(5, second.Total);
        Assert.Empty((await List(page: 9, size: 2)).Rows);
    }

    [Fact]
    public async Task Codes_are_found_from_their_start()
    {
        Assert.Equal(new[] { 2 }, Ids(await List("KK-2", "sku")));
        Assert.Equal(new[] { 1 }, Ids(await List("590123", "ean")));
        Assert.Equal(new[] { 4 }, Ids(await List("4", "id")));
        Assert.Empty((await List("abc", "id")).Rows);
    }
}
