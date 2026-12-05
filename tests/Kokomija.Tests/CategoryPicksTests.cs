using System.Globalization;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Layout;
using Kokomija.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// Menu i kategorie (the owner's request, 2026-12-05): the top bar by place, and the home page's categories, each with a favourite
/// product whose photo is the card's.
/// </summary>
public sealed class CategoryPicksTests : IDisposable
{
    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "kk-picks-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;

    public CategoryPicksTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "img", "products"));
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

    private static NavCategoryViewModel Nav(int id, string name, bool inBar = true, string? photo = null, params NavCategoryViewModel[] children) =>
        new() { Id = id, Name = name, Slug = name.ToLowerInvariant(), InTopBar = inBar, PhotoUrl = photo, Children = children };

    // ---------- The top bar ----------

    [Fact]
    public void The_bar_follows_the_owner_s_places_and_a_newly_ticked_one_comes_after()
    {
        var shown = new[] { Nav(1, "K1"), Nav(2, "K2"), Nav(3, "K3", inBar: false), Nav(4, "K4"), Nav(5, "K5") };

        // Places: K5 first, then K1; K2 and K4 were ticked on the Kategorie page since, so they follow in the panel's order
        Assert.Equal(["K5", "K1", "K2", "K4"], ShopMenu.Bar(shown, c => c.Id, c => c.InTopBar, [5, 1]).Select(c => c.Name));
        // Never placed: the panel's order, four at most
        Assert.Equal(["K1", "K2", "K4", "K5"], ShopMenu.Bar(shown, c => c.Id, c => c.InTopBar, []).Select(c => c.Name));
        // A placed one taken out of the bar (unticked) is not shown
        Assert.Equal(["K1", "K2", "K4", "K5"], ShopMenu.Bar(shown, c => c.Id, c => c.InTopBar, [3]).Select(c => c.Name));
    }

    [Theory]
    [InlineData("3,1", new[] { 3, 1 })]
    [InlineData(" 3, 1 ,x,,1,-2,0", new[] { 3, 1 })]
    [InlineData("", new int[0])]
    [InlineData(null, new int[0])]
    public void The_bar_s_places_are_read_safely(string? stored, int[] expected) =>
        Assert.Equal(expected, ShopMenu.ParseIds(stored));

    [Fact]
    public void A_top_bar_place_takes_a_shown_main_category_once()
    {
        var mains = new[] { Nav(1, "K1", children: Nav(11, "Sub")), Nav(2, "K2") };

        Assert.Empty(HomeCategories.CheckTopBar([2, null, 1, null], mains));
        Assert.Equal([new PickError(2, PickProblem.Twice, 0)], HomeCategories.CheckTopBar([2, null, 2, null], mains));
        // A subcategory, or one deleted since the page was opened
        Assert.Equal([new PickError(0, PickProblem.Unknown), new PickError(1, PickProblem.Unknown)], HomeCategories.CheckTopBar([11, 99, null, null], mains));
    }

    // ---------- The home page's places ----------

    [Fact]
    public void The_home_places_are_kept_and_read_back()
    {
        var places = new[] { new HomePlace(3, 17), new HomePlace(5, null) };

        Assert.Equal(places, HomeCategories.Parse(HomeCategories.Serialize(places)));
        Assert.Null(HomeCategories.Parse(null)); // never saved: every main category
        Assert.Null(HomeCategories.Parse("{not json"));
        Assert.Empty(HomeCategories.Parse("[]")!); // saved empty: the section is left out
    }

    [Fact]
    public void Until_saved_every_main_category_shows_and_then_only_the_places_in_order()
    {
        var bluzki = Nav(11, "Bluzki");
        var mains = new[] { Nav(1, "Damskie", children: bluzki), Nav(2, "Męskie"), Nav(3, "Akcesoria") };

        var all = HomeCategories.Choose(mains, null);
        Assert.Equal(["Damskie", "Męskie", "Akcesoria"], all.Select(c => c.Category.Name));
        Assert.All(all, c => Assert.True(c.IsMain));

        // A subcategory may be a place; one gone from the shop and one already shown are skipped
        var chosen = HomeCategories.Choose(mains, [new(11, 7), new(99, null), new(2, null), new(11, null)]);
        Assert.Equal(["Bluzki", "Męskie"], chosen.Select(c => c.Category.Name));
        Assert.Equal([false, true], chosen.Select(c => c.IsMain));
        Assert.Equal(7, chosen[0].Favourite);
    }

    [Fact]
    public async Task A_card_shows_its_favourite_s_photo_else_its_own_else_its_newest_product_s()
    {
        var damskie = Nav(1, "Damskie", photo: "/img/categories/d.jpg");
        var bare = Nav(2, "Męskie");
        var inSub = new CategoryProduct(7, "Bluzka", CategoryId: 11, ParentId: 1, "/img/products/b.jpg", Shown: true);
        var elsewhere = new CategoryProduct(8, "Bokserki", CategoryId: 2, ParentId: null, "/img/products/x.jpg", Shown: true);
        var hidden = inSub with { Shown = false };
        var asked = 0;
        Task<string?> Newest() { asked++; return Task.FromResult<string?>("/img/products/new.jpg"); }

        Assert.Equal("/img/products/b.jpg", await HomeCategories.PhotoAsync(damskie, inSub, Newest)); // in its subcategory counts
        Assert.Equal("/img/categories/d.jpg", await HomeCategories.PhotoAsync(damskie, elsewhere, Newest)); // moved away since
        Assert.Equal("/img/categories/d.jpg", await HomeCategories.PhotoAsync(damskie, hidden, Newest)); // hidden since
        Assert.Equal(0, asked); // the newest product is only looked for when needed
        Assert.Equal("/img/products/new.jpg", await HomeCategories.PhotoAsync(bare, null, Newest));
    }

    [Fact]
    public void A_home_place_s_favourite_must_be_shown_have_a_photo_and_be_in_its_category()
    {
        var mains = new[] { Nav(1, "Damskie", children: Nav(11, "Bluzki")), Nav(2, "Męskie"), Nav(3, "Akcesoria") };
        var products = new Dictionary<int, CategoryProduct>
        {
            [7] = new(7, "Bluzka", 11, 1, "/img/products/b.jpg", true),
            [8] = new(8, "Bokserki", 2, null, "/img/products/x.jpg", true),
            [9] = new(9, "Bez zdjęcia", 1, null, null, true),
            [10] = new(10, "Ukryta", 1, null, "/img/products/u.jpg", false),
        };

        // A product in a subcategory is a favourite of the main one too; no favourite is fine
        Assert.Empty(HomeCategories.Check([new(1, 7), new(11, 7), null, new(2, null)], mains, products));
        Assert.Equal(
            [
                new PickError(0, PickProblem.ProductElsewhere),
                new PickError(1, PickProblem.ProductUnavailable),
                new PickError(2, PickProblem.ProductUnavailable),
                new PickError(3, PickProblem.ProductUnavailable),
                new PickError(4, PickProblem.Twice, 1),
                new PickError(5, PickProblem.Unknown),
            ],
            HomeCategories.Check([new(11, 8), new(1, 9), new(2, 10), new(3, 404), new(1, null), new(99, null)], mains, products));
    }

    // ---------- Saved and shown, over a database ----------

    private string Photo(string name)
    {
        File.WriteAllBytes(Path.Combine(_webRoot, "img", "products", name), [1, 2, 3]);
        return "/img/products/" + name;
    }

    private (StorefrontNavigationService Navigation, CategoryPicks Picks) Shop(IServiceScope scope)
    {
        // A fresh cache each time: in the shop, a save moves the catalogue's version on (the interceptor isn't in this database)
        var cache = new CatalogueCache(new MemoryCache(new MemoryCacheOptions()));
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var site = new Site(_webRoot);
        var navigation = new StorefrontNavigationService(unitOfWork, NullLogger<StorefrontNavigationService>.Instance, cache, site);
        return (navigation, new CategoryPicks(unitOfWork, navigation, cache, site, NullLogger<CategoryPicks>.Instance));
    }

    [Fact]
    public async Task The_top_bar_and_the_home_page_show_what_the_owner_saved()
    {
        int damskie, bluzki, meskie, akcesoria, ukryta, favourite;
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var mains = new[]
            {
                new Category { Name = "Damskie", Slug = "damskie", DisplayOrder = 1, ShowInNavbar = true },
                new Category { Name = "Męskie", Slug = "meskie", DisplayOrder = 2, ShowInNavbar = true },
                new Category { Name = "Akcesoria", Slug = "akcesoria", DisplayOrder = 3, ShowInNavbar = false },
                new Category { Name = "Ukryta", Slug = "ukryta", DisplayOrder = 4, ShowInNavbar = true, IsActive = false },
            };
            db.Categories.AddRange(mains);
            await db.SaveChangesAsync();
            var sub = new Category { Name = "Bluzki", Slug = "bluzki", ParentCategoryId = mains[0].Id, ShowInNavbar = true };
            db.Categories.Add(sub);
            await db.SaveChangesAsync();
            (damskie, meskie, akcesoria, ukryta, bluzki) = (mains[0].Id, mains[1].Id, mains[2].Id, mains[3].Id, sub.Id);

            var older = new Product { Name = "Starsza", Price = 10m, IsActive = true, CategoryId = meskie, CreatedAt = DateTime.UtcNow.AddDays(-9) };
            var newer = new Product { Name = "Nowsza", Price = 10m, IsActive = true, CategoryId = meskie, CreatedAt = DateTime.UtcNow.AddDays(-1) };
            var bluzka = new Product { Name = "Bluzka", Price = 49m, IsActive = true, CategoryId = bluzki, CreatedAt = DateTime.UtcNow.AddDays(-5) };
            db.Products.AddRange(older, newer, bluzka);
            await db.SaveChangesAsync();
            db.Set<ProductImage>().AddRange(
                new ProductImage { ProductId = older.Id, ImageUrl = Photo("older.jpg"), IsPrimary = true },
                new ProductImage { ProductId = newer.Id, ImageUrl = Photo("newer.jpg"), IsPrimary = true },
                new ProductImage { ProductId = bluzka.Id, ImageUrl = Photo("bluzka-2.jpg"), DisplayOrder = 2 },
                new ProductImage { ProductId = bluzka.Id, ImageUrl = Photo("bluzka.jpg"), IsPrimary = true });
            await db.SaveChangesAsync();
            favourite = bluzka.Id;
        }

        // Never saved: every shown main category on the home page, each with its newest product's photo when it has no photo of its own
        using (var scope = _services.CreateScope())
        {
            var (_, picks) = Shop(scope);
            var cards = await picks.HomeCardsAsync();
            Assert.Equal(["Damskie", "Męskie", "Akcesoria"], cards.Select(c => c.Name));
            Assert.Equal(["/img/products/bluzka.jpg", "/img/products/newer.jpg", null], cards.Select(c => c.PhotoUrl));
        }

        // The owner saves the bar (Męskie, then Akcesoria) and three home places (a subcategory with its favourite first)
        using (var scope = _services.CreateScope())
        {
            var (_, picks) = Shop(scope);
            await picks.SaveTopBarAsync([meskie, akcesoria]);
            await picks.SaveHomeAsync([new(bluzki, favourite), new(meskie, null), new(damskie, favourite)]);
        }

        using (var scope = _services.CreateScope())
        {
            var (navigation, picks) = Shop(scope);
            Assert.Equal(["Męskie", "Akcesoria"], (await navigation.GetCategoriesAsync()).Select(c => c.Name));

            // The Kategorie page's tick boxes say the same; a hidden main category keeps its own for when it comes back
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ticks = await db.Categories.Where(c => c.ParentCategoryId == null).ToDictionaryAsync(c => c.Id, c => c.ShowInNavbar);
            Assert.Equal(new Dictionary<int, bool> { [damskie] = false, [meskie] = true, [akcesoria] = true, [ukryta] = true }, ticks);

            var cards = await picks.HomeCardsAsync();
            Assert.Equal(["Bluzki", "Męskie", "Damskie"], cards.Select(c => c.Name));
            Assert.Equal(["/img/products/bluzka.jpg", "/img/products/newer.jpg", "/img/products/bluzka.jpg"], cards.Select(c => c.PhotoUrl));
            Assert.Empty(cards[0].Children); // a subcategory card lists no subcategories
            Assert.Equal(["Bluzki"], cards[2].Children.Select(c => c.Name));
        }

        // Saved empty: the section is left out
        using (var scope = _services.CreateScope())
        {
            var (_, picks) = Shop(scope);
            await picks.SaveHomeAsync([]);
        }
        using (var scope = _services.CreateScope())
        {
            Assert.Empty(await Shop(scope).Picks.HomeCardsAsync());
        }
    }

    // ---------- Tick boxes posted as "1" (the sign-in error of 2026-12-05) ----------

    // Posted as a form sends it: a ticked box comes as "true,false" (the box and its hidden field)
    private static async Task<(ModelBindingResult Result, ModelStateEntry? Entry)> Bind(Type type, string? posted)
    {
        var state = new ModelStateDictionary();
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor(), state);
        var values = new Dictionary<string, StringValues>();
        if (posted != null) values["RememberMe"] = posted.Length == 0 ? new StringValues("") : new StringValues(posted.Split(','));
        var provider = new QueryStringValueProvider(BindingSource.Query, new QueryCollection(values), CultureInfo.InvariantCulture);
        var metadata = new EmptyModelMetadataProvider().GetMetadataForType(type);
        var context = DefaultModelBindingContext.CreateBindingContext(action, provider, metadata, bindingInfo: null, modelName: "RememberMe");
        await new LenientBooleanBinder().BindModelAsync(context);
        return (context.Result, state.TryGetValue("RememberMe", out var entry) ? entry : null);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("on", true)]
    [InlineData("TRUE", true)]
    [InlineData("true,false", true)] // a ticked box and its hidden field
    [InlineData("0", false)]
    [InlineData("false", false)]
    public async Task A_yes_or_no_reads_whichever_way_it_is_sent(string posted, bool expected)
    {
        var (result, entry) = await Bind(typeof(bool), posted);

        Assert.True(result.IsModelSet);
        Assert.Equal(expected, result.Model);
        // The page drawn again reads this back into the tick box: a bool, never the text
        Assert.Equal(expected, entry!.RawValue);
        Assert.Empty(entry.Errors);
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("")]
    public async Task Anything_else_is_a_mistake_the_page_can_still_be_drawn_with(string posted)
    {
        var (result, entry) = await Bind(typeof(bool), posted);

        Assert.False(result.IsModelSet);
        Assert.Single(entry!.Errors);
        Assert.Null(entry.RawValue); // drawing the form again falls back to the model's own value instead of stopping
    }

    [Fact]
    public async Task An_empty_maybe_is_no_answer_and_a_missing_one_is_left_alone()
    {
        var (empty, emptyEntry) = await Bind(typeof(bool?), "");
        Assert.True(empty.IsModelSet);
        Assert.Null(empty.Model);
        Assert.Empty(emptyEntry!.Errors);

        var (missing, missingEntry) = await Bind(typeof(bool), null);
        Assert.False(missing.IsModelSet);
        Assert.Null(missingEntry);
    }

    [Fact]
    public void Only_forms_addresses_and_routes_use_it()
    {
        var provider = new LenientBooleanBinderProvider();
        var metadata = new EmptyModelMetadataProvider();

        Assert.NotNull(provider.GetBinder(new BinderContext(metadata.GetMetadataForType(typeof(bool)), null)));
        Assert.NotNull(provider.GetBinder(new BinderContext(metadata.GetMetadataForType(typeof(bool?)), BindingSource.Form)));
        Assert.Null(provider.GetBinder(new BinderContext(metadata.GetMetadataForType(typeof(bool)), BindingSource.Body)));
        Assert.Null(provider.GetBinder(new BinderContext(metadata.GetMetadataForType(typeof(bool)), BindingSource.Header)));
        Assert.Null(provider.GetBinder(new BinderContext(metadata.GetMetadataForType(typeof(int)), null)));
    }

    private sealed class BinderContext(ModelMetadata metadata, BindingSource? source) : ModelBinderProviderContext
    {
        public override BindingInfo BindingInfo { get; } = new() { BindingSource = source };
        public override ModelMetadata Metadata { get; } = metadata;
        public override IModelMetadataProvider MetadataProvider { get; } = new EmptyModelMetadataProvider();
        public override IModelBinder CreateBinder(ModelMetadata metadata) => throw new NotSupportedException();
    }
}
