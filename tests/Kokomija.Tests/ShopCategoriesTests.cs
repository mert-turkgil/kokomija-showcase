using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// Categories in the shop (the owner's rules, 2026-12-05): the top bar holds four, every category is reachable anyway, and
/// deleting one is for good: its products are left without a category and its photos leave the server.
/// </summary>
public sealed class ShopCategoriesTests : IDisposable
{
    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "kk-categories-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;

    public ShopCategoriesTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "img", "categories"));
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        collection.AddScoped<IUnitOfWork, UnitOfWork>();
        _services = collection.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        try { Directory.Delete(_webRoot, true); } catch (IOException) { }
    }

    private sealed class Site(string webRoot) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = webRoot;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Kokomija";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = webRoot;
        public string EnvironmentName { get; set; } = "Production";
    }

    private string Photo(string name)
    {
        File.WriteAllBytes(Path.Combine(_webRoot, "img", "categories", name), [1, 2, 3]);
        return CategoryPhotos.Folder + name;
    }

    private bool Exists(string name) => File.Exists(Path.Combine(_webRoot, "img", "categories", name));

    private ApplicationDbContext Db(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    [Fact]
    public async Task Deleting_a_category_leaves_its_products_without_one_and_its_photos_leave_the_server()
    {
        var damskie = new Category { Name = "Damskie", Slug = "damskie", ShowInNavbar = true, ImageUrl = Photo("a1.jpg") };
        Photo("a1.w320.webp");
        Photo("a1.w640.webp");
        var meskie = new Category { Name = "Męskie", Slug = "meskie", ShowInNavbar = true, ImageUrl = Photo("b2.jpg") };
        Photo("b2.w320.webp");
        int bluzkiId, p1, p2, p3;
        using (var scope = _services.CreateScope())
        {
            var db = Db(scope);
            db.Categories.AddRange(damskie, meskie);
            await db.SaveChangesAsync();
            var bluzki = new Category { Name = "Bluzki", Slug = "bluzki", ParentCategoryId = damskie.Id, ImageUrl = Photo("c3.jpg") };
            var spodnie = new Category { Name = "Spodnie", Slug = "spodnie", ParentCategoryId = damskie.Id };
            db.Categories.AddRange(bluzki, spodnie);
            await db.SaveChangesAsync();
            bluzkiId = bluzki.Id;
            var products = new[]
            {
                new Product { Name = "Majtki", Price = 9.95m, IsActive = true, CategoryId = damskie.Id },
                new Product { Name = "Bluzka", Price = 49m, IsActive = true, CategoryId = bluzki.Id },
                new Product { Name = "Bokserki", Price = 55m, IsActive = true, CategoryId = meskie.Id },
            };
            db.Products.AddRange(products);
            await db.SaveChangesAsync();
            (p1, p2, p3) = (products[0].Id, products[1].Id, products[2].Id);
        }

        CategoryRemoved? removed;
        using (var scope = _services.CreateScope())
        {
            var removal = new CategoryRemoval(scope.ServiceProvider.GetRequiredService<IUnitOfWork>(), new Site(_webRoot), NullLogger<CategoryRemoval>.Instance);
            removed = await removal.DeleteAsync(damskie.Id, "owner");
            Assert.Null(await removal.DeleteAsync(damskie.Id, "owner")); // gone already
        }

        Assert.Equal(new CategoryRemoved("Damskie", 3, 2, 2), removed);
        using (var scope = _services.CreateScope())
        {
            var db = Db(scope);
            // Its products and its subcategory's are left without one; another category's keep theirs
            Assert.Null((await db.Products.FindAsync(p1))!.CategoryId);
            Assert.Null((await db.Products.FindAsync(p2))!.CategoryId);
            Assert.Equal(meskie.Id, (await db.Products.FindAsync(p3))!.CategoryId);

            // The rows stay for old orders, coupons and promotions, out of sight and without photos
            var family = await db.Categories.Where(c => c.Id == damskie.Id || c.ParentCategoryId == damskie.Id).ToListAsync();
            Assert.Equal(3, family.Count);
            Assert.All(family, c =>
            {
                Assert.True(c.IsDeleted);
                Assert.False(c.IsActive);
                Assert.False(c.ShowInNavbar);
                Assert.Null(c.ImageUrl);
                Assert.Equal("owner", c.DeletedBy);
            });
            Assert.False((await db.Categories.FindAsync(meskie.Id))!.IsDeleted);
            Assert.True(family.Single(c => c.Id == bluzkiId).IsDeleted);
        }

        // Its photos and their sizes are gone; another category's stay
        Assert.False(Exists("a1.jpg"));
        Assert.False(Exists("a1.w320.webp"));
        Assert.False(Exists("a1.w640.webp"));
        Assert.False(Exists("c3.jpg"));
        Assert.True(Exists("b2.jpg"));
        Assert.True(Exists("b2.w320.webp"));
    }

    [Theory]
    [InlineData("/img/brand/kokomija-logo.png")]
    [InlineData("categories/women.jpg")]
    [InlineData("https://example.com/photo.jpg")]
    [InlineData("/img/categories/../brand/logo.png")]
    [InlineData("/img/categories/sub/x.jpg")]
    [InlineData("")]
    [InlineData(null)]
    public void Only_a_photo_the_panel_uploaded_is_ever_deleted(string? url)
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "img", "brand"));
        var logo = Path.Combine(_webRoot, "img", "brand", "logo.png");
        File.WriteAllBytes(logo, [1]);

        Assert.False(CategoryPhotos.Delete(_webRoot, url));
        Assert.True(File.Exists(logo));
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(false, 3, true)]
    [InlineData(false, 4, false)]
    [InlineData(false, 6, false)]
    [InlineData(true, 4, true)] // already there: an edit never throws it out
    public void The_top_bar_has_room_for_four(bool alreadyThere, int othersThere, bool room) =>
        Assert.Equal(room, ShopMenu.HasRoom(alreadyThere, othersThere));

    [Fact]
    public async Task The_top_bar_shows_four_and_every_shown_category_is_listed_for_the_shop()
    {
        using (var scope = _services.CreateScope())
        {
            var db = Db(scope);
            for (var i = 1; i <= 6; i++)
                db.Categories.Add(new Category { Name = $"K{i}", Slug = $"k{i}", DisplayOrder = i, ShowInNavbar = i != 2 });
            db.Categories.Add(new Category { Name = "Ukryta", Slug = "ukryta", DisplayOrder = 7, ShowInNavbar = true, IsActive = false });
            db.Categories.Add(new Category { Name = "Usunięta", Slug = "usunieta", DisplayOrder = 8, ShowInNavbar = true, IsDeleted = true });
            await db.SaveChangesAsync();
            var first = await db.Categories.SingleAsync(c => c.Slug == "k1");
            db.Categories.Add(new Category { Name = "Bluzki", Slug = "bluzki", ParentCategoryId = first.Id, ShowInNavbar = true, ImageUrl = Photo("d4.jpg") });
            db.Categories.Add(new Category { Name = "Poza menu", Slug = "poza-menu", ParentCategoryId = first.Id, ShowInNavbar = false });
            await db.SaveChangesAsync();
        }

        using var read = _services.CreateScope();
        var navigation = new StorefrontNavigationService(read.ServiceProvider.GetRequiredService<IUnitOfWork>(), NullLogger<StorefrontNavigationService>.Instance,
            new CatalogueCache(new MemoryCache(new MemoryCacheOptions())), new Site(_webRoot));

        // The bar: the first four the owner put there, in order (K2 is not one of them)
        Assert.Equal(["K1", "K3", "K4", "K5"], (await navigation.GetCategoriesAsync()).Select(c => c.Name));

        // Everywhere else: every shown one, in or out of the bar
        var all = await navigation.GetAllCategoriesAsync();
        Assert.Equal(["K1", "K2", "K3", "K4", "K5", "K6"], all.Select(c => c.Name));

        // A subcategory's menu lists it with its own photo
        var bluzki = Assert.Single(all[0].Children);
        Assert.Equal("/img/categories/d4.jpg", bluzki.PhotoUrl);
    }
}
