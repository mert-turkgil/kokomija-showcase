using System.Globalization;
using System.Text.Json;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Layout;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services;

/// <summary>One place in the home page's Kategorie section: a category (main or sub) and, when chosen, its favourite product.</summary>
public sealed record HomePlace(int CategoryId, int? ProductId);

/// <summary>A product as the picks know it: where it is, and the photo its card shows (only when the file is there).</summary>
/// <param name="Shown">Active, not for companies only, and in a category the shop shows.</param>
public sealed record CategoryProduct(int Id, string Name, int? CategoryId, int? ParentId, string? PhotoUrl, bool Shown)
{
    /// <summary>In this category or in one of its subcategories.</summary>
    public bool In(int categoryId) => CategoryId == categoryId || ParentId == categoryId;

    /// <summary>Can stand for a category on the home page.</summary>
    public bool Usable => Shown && PhotoUrl != null;
}

public enum PickProblem
{
    /// <summary>The same category in two places.</summary>
    Twice,
    /// <summary>Not a category the shop shows (deleted or hidden since the page was opened), or not a main one for the top bar.</summary>
    Unknown,
    /// <summary>The favourite is hidden, for companies only, gone, or has no photo.</summary>
    ProductUnavailable,
    /// <summary>The favourite is in another category.</summary>
    ProductElsewhere,
}

/// <summary>What is wrong with one place (counted from 0); <paramref name="FirstPlace"/> is where a repeated category already is.</summary>
public sealed record PickError(int Place, PickProblem Problem, int FirstPlace = -1);

/// <summary>
/// The owner's picks in Treści na stronie → Menu i kategorie (2026-12-05): the top bar's categories by place, and the home page's
/// Kategorie section, each place a category and its favourite product, whose photo is the card's. The rules here are plain, so
/// they are tested; <see cref="CategoryPicks"/> keeps them in SiteSettings.
/// </summary>
public static class HomeCategories
{
    /// <summary>Places in the home page's Kategorie section: two rows of four on a computer.</summary>
    public const int Places = 8;

    public const string SettingsCategory = "Home";
    public const string SettingsKey = "Home.Categories";

    private sealed record Stored(int C, int? P);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The saved places; null when the owner never saved them (or the value can't be read): then every main category shows.</summary>
    public static IReadOnlyList<HomePlace>? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<Stored>>(value, Json)?
                .Where(s => s.C > 0)
                .Select(s => new HomePlace(s.C, s.P is > 0 ? s.P : null))
                .Take(Places)
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Serialize(IEnumerable<HomePlace> places) =>
        JsonSerializer.Serialize(places.Select(p => new { c = p.CategoryId, p = p.ProductId }));

    /// <summary>Every category a home place can show: the main ones and, under each, its subcategories in the menu.</summary>
    public static IEnumerable<(NavCategoryViewModel Category, NavCategoryViewModel? Main)> Choices(IReadOnlyList<NavCategoryViewModel> mains) =>
        mains.SelectMany(m => new[] { (m, (NavCategoryViewModel?)null) }.Concat(m.Children.Select(c => (c, (NavCategoryViewModel?)m))));

    /// <summary>
    /// The cards in order, with the favourite each one asked for. Never saved: every main category. Saved: the places in order; a
    /// category that left the shop is skipped, and so is one already shown.
    /// </summary>
    public static IReadOnlyList<(NavCategoryViewModel Category, bool IsMain, int? Favourite)> Choose(
        IReadOnlyList<NavCategoryViewModel> mains, IReadOnlyList<HomePlace>? places)
    {
        if (places == null) return mains.Select(m => (m, true, (int?)null)).ToList();

        var choices = Choices(mains).ToDictionary(c => c.Category.Id);
        var seen = new HashSet<int>();
        return places
            .Where(p => choices.ContainsKey(p.CategoryId) && seen.Add(p.CategoryId))
            .Select(p => (choices[p.CategoryId].Category, choices[p.CategoryId].Main == null, p.ProductId))
            .ToList();
    }

    /// <summary>
    /// A card's photo: its favourite product's, while that product is still in the category with a photo; else the category's own;
    /// else its newest product's (<paramref name="newest"/>, asked only when needed); else none (the sewn placeholder).
    /// </summary>
    public static async Task<string?> PhotoAsync(NavCategoryViewModel category, CategoryProduct? favourite, Func<Task<string?>> newest)
    {
        if (favourite is { Usable: true } && favourite.In(category.Id)) return favourite.PhotoUrl;
        return category.PhotoUrl ?? await newest();
    }

    /// <summary>What is wrong with the home places as posted (null = an empty place); empty when they can be saved.</summary>
    public static IReadOnlyList<PickError> Check(IReadOnlyList<HomePlace?> places, IReadOnlyList<NavCategoryViewModel> mains,
        IReadOnlyDictionary<int, CategoryProduct> products)
    {
        var choices = Choices(mains).Select(c => c.Category.Id).ToHashSet();
        var first = new Dictionary<int, int>();
        var errors = new List<PickError>();
        for (var i = 0; i < places.Count; i++)
        {
            if (places[i] is not { } place) continue;
            if (!choices.Contains(place.CategoryId)) { errors.Add(new(i, PickProblem.Unknown)); continue; }
            if (first.TryGetValue(place.CategoryId, out var at)) { errors.Add(new(i, PickProblem.Twice, at)); continue; }
            first[place.CategoryId] = i;

            if (place.ProductId is not int productId) continue;
            if (!products.TryGetValue(productId, out var product) || !product.Usable) errors.Add(new(i, PickProblem.ProductUnavailable));
            else if (!product.In(place.CategoryId)) errors.Add(new(i, PickProblem.ProductElsewhere));
        }
        return errors;
    }

    /// <summary>What is wrong with the top bar's places as posted (null = empty); only main categories the shop shows.</summary>
    public static IReadOnlyList<PickError> CheckTopBar(IReadOnlyList<int?> places, IReadOnlyList<NavCategoryViewModel> mains)
    {
        var ids = mains.Select(m => m.Id).ToHashSet();
        var first = new Dictionary<int, int>();
        var errors = new List<PickError>();
        for (var i = 0; i < places.Count; i++)
        {
            if (places[i] is not int id) continue;
            if (i >= ShopMenu.TopBar || !ids.Contains(id)) errors.Add(new(i, PickProblem.Unknown));
            else if (first.TryGetValue(id, out var at)) errors.Add(new(i, PickProblem.Twice, at));
            else first[id] = i;
        }
        return errors;
    }
}

public interface ICategoryPicks
{
    /// <summary>The home page's Kategorie section: a card per category, its photo already chosen. Empty when the owner emptied it.</summary>
    Task<IReadOnlyList<NavCategoryViewModel>> HomeCardsAsync();

    /// <summary>The saved home places; null while the owner never saved them.</summary>
    Task<IReadOnlyList<HomePlace>?> HomePlacesAsync();

    /// <summary>Products by id, as the picks know them (for the checks and the panel's labels).</summary>
    Task<IReadOnlyDictionary<int, CategoryProduct>> ProductsAsync(IEnumerable<int> ids);

    /// <summary>Saves checked home places, in order, empty places left out.</summary>
    Task SaveHomeAsync(IReadOnlyList<HomePlace> places);

    /// <summary>
    /// Saves a checked top bar, in order: these main categories are in it (ShowInNavbar, as the Kategorie page's tick box shows) and
    /// every other shown one is not.
    /// </summary>
    Task SaveTopBarAsync(IReadOnlyList<int> ids);
}

public sealed class CategoryPicks(IUnitOfWork unitOfWork, IStorefrontNavigationService navigation, ICatalogueCache catalogue,
    IWebHostEnvironment environment, ILogger<CategoryPicks> logger) : ICategoryPicks
{
    private sealed record Saved(IReadOnlyList<HomePlace>? Places);

    public async Task<IReadOnlyList<NavCategoryViewModel>> HomeCardsAsync()
    {
        try
        {
            // Every home visit reads it: kept with the catalogue's version, so a product, category or setting saved shows at once
            return await catalogue.GetAsync<IReadOnlyList<NavCategoryViewModel>>("home:category-cards:" + CultureInfo.CurrentCulture.Name, async () =>
            {
                var chosen = HomeCategories.Choose(await navigation.GetAllCategoriesAsync(), await HomePlacesAsync());
                var favourites = await ProductsAsync(chosen.Select(c => c.Favourite).OfType<int>());
                var cards = new List<NavCategoryViewModel>();
                foreach (var (category, isMain, favourite) in chosen)
                {
                    var product = favourite is int id ? favourites.GetValueOrDefault(id) : null;
                    cards.Add(new NavCategoryViewModel
                    {
                        Id = category.Id,
                        Name = category.Name,
                        Slug = category.Slug,
                        ImageUrl = category.ImageUrl,
                        PhotoUrl = await HomeCategories.PhotoAsync(category, product, () => NewestPhotoAsync(category.Id)),
                        Children = isMain ? category.Children : Array.Empty<NavCategoryViewModel>(),
                    });
                }
                return cards;
            });
        }
        catch (Exception ex)
        {
            // The home page shows without the section rather than not at all
            logger.LogError(ex, "Could not build the home page's categories");
            return Array.Empty<NavCategoryViewModel>();
        }
    }

    public async Task<IReadOnlyList<HomePlace>?> HomePlacesAsync() =>
        (await catalogue.GetAsync("home:category-places", async () =>
        {
            var row = (await unitOfWork.SiteSettings.FindAsync(s => s.Category == HomeCategories.SettingsCategory && s.Key == HomeCategories.SettingsKey))
                .FirstOrDefault();
            return new Saved(HomeCategories.Parse(row?.Value));
        })).Places;

    public async Task<IReadOnlyDictionary<int, CategoryProduct>> ProductsAsync(IEnumerable<int> ids)
    {
        var wanted = ids.Distinct().ToList();
        if (wanted.Count == 0) return new Dictionary<int, CategoryProduct>();

        var rows = await unitOfWork.Products.Query()
            .AsNoTracking()
            .Where(p => wanted.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.CategoryId,
                ParentId = p.Category == null ? null : p.Category.ParentCategoryId,
                Shown = p.IsActive && !p.IsBusinessOnly && p.Category != null && p.Category.IsActive && !p.Category.IsDeleted,
                // The photo its card shows
                Photo = p.Images.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder).ThenBy(i => i.Id).Select(i => i.ImageUrl).FirstOrDefault(),
            })
            .ToListAsync();
        return rows.ToDictionary(r => r.Id, r => new CategoryProduct(r.Id, r.Name, r.CategoryId, r.ParentId, WebImages.Existing(environment, r.Photo), r.Shown));
    }

    public async Task SaveHomeAsync(IReadOnlyList<HomePlace> places)
    {
        await SetAsync(HomeCategories.SettingsCategory, HomeCategories.SettingsKey, HomeCategories.Serialize(places.Take(HomeCategories.Places)));
        await unitOfWork.SaveChangesAsync();
    }

    public async Task SaveTopBarAsync(IReadOnlyList<int> ids)
    {
        var bar = ids.Take(ShopMenu.TopBar).ToList();
        // Only the main categories the shop shows: a hidden one keeps its tick for when it comes back
        var mains = await unitOfWork.Categories.FindAsync(c => c.ParentCategoryId == null && c.IsActive && !c.IsDeleted);
        foreach (var main in mains) main.ShowInNavbar = bar.Contains(main.Id);
        await SetAsync(ShopMenu.SettingsCategory, ShopMenu.TopBarKey, ShopMenu.FormatIds(bar));
        await unitOfWork.SaveChangesAsync();
    }

    // The newest product in the category (or its subcategories) whose photo is on the server
    private async Task<string?> NewestPhotoAsync(int categoryId)
    {
        var photos = await unitOfWork.Products.Query()
            .AsNoTracking()
            .Where(p => p.IsActive && !p.IsBusinessOnly && p.Category != null && p.Category.IsActive && !p.Category.IsDeleted
                && (p.CategoryId == categoryId || p.Category.ParentCategoryId == categoryId) && p.Images.Any())
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
            .Select(p => p.Images.OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder).ThenBy(i => i.Id).Select(i => i.ImageUrl).First())
            .Take(5)
            .ToListAsync();
        return photos.Select(url => WebImages.Existing(environment, url)).FirstOrDefault(url => url != null);
    }

    private async Task SetAsync(string category, string key, string value)
    {
        var row = (await unitOfWork.SiteSettings.FindAsync(s => s.Category == category && s.Key == key)).FirstOrDefault();
        if (row != null) row.Value = value;
        else await unitOfWork.SiteSettings.AddAsync(new SiteSetting { Key = key, Value = value, Category = category });
    }
}
