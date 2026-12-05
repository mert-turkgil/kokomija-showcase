using Kokomija.Models.ViewModels.Admin;
using Kokomija.Models.ViewModels.Layout;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Treści na stronie → Menu i kategorie (the owner's request, 2026-12-05): which categories are in the shop's top bar, by place, and
/// which are on the home page, each with its favourite product, whose photo is the card's. The categories themselves are changed in
/// Katalog → Kategorie; this page only chooses among them. The rules are <see cref="HomeCategories"/>, kept by <see cref="ICategoryPicks"/>.
/// </summary>
[Authorize(Roles = StaffRoles.Content)]
public class AdminShopMenuController : Controller
{
    private readonly IStorefrontNavigationService _navigation;
    private readonly ICategoryPicks _picks;
    private readonly ILocalizationService _l;

    public AdminShopMenuController(IStorefrontNavigationService navigation, ICategoryPicks picks, ILocalizationService localizer)
    {
        _navigation = navigation;
        _picks = picks;
        _l = localizer;
    }

    public async Task<IActionResult> Index()
    {
        var places = await _picks.HomePlacesAsync();
        // Never saved: the places start as the page shows now, every main category in order
        var home = places?.Select(p => new AdminHomePlaceInput { CategoryId = p.CategoryId, ProductId = p.ProductId }).ToList()
            ?? (await _navigation.GetAllCategoriesAsync()).Take(HomeCategories.Places).Select(c => new AdminHomePlaceInput { CategoryId = c.Id }).ToList();
        return View(await BuildAsync(await CurrentTopBarAsync(), null, home, null, places != null));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveTopBar(int?[]? topBar)
    {
        var places = Places(topBar, ShopMenu.TopBar);
        var mains = await _navigation.GetAllCategoriesAsync();
        var errors = HomeCategories.CheckTopBar(places, mains);
        if (errors.Count > 0)
        {
            var messages = new string?[ShopMenu.TopBar];
            foreach (var error in errors) messages[error.Place] = Message(error);
            var saved = await _picks.HomePlacesAsync();
            return View(nameof(Index), await BuildAsync(places, messages, Inputs(saved), null, saved != null));
        }

        await _picks.SaveTopBarAsync(places.OfType<int>().ToList());
        TempData["MenuNotice"] = _l["AdminMenu_TopBarSaved"].ToString();
        return Redirect(Url.Action(nameof(Index)) + "#top-bar");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveHome(List<AdminHomePlaceInput>? home)
    {
        var inputs = (home ?? new()).Take(HomeCategories.Places).ToList();
        // A favourite without a category is an empty place
        var places = inputs.Select(h => h.CategoryId is int id ? new HomePlace(id, h.ProductId) : null).ToList();
        var mains = await _navigation.GetAllCategoriesAsync();
        var products = await _picks.ProductsAsync(places.Select(p => p?.ProductId).OfType<int>());
        var errors = HomeCategories.Check(places, mains, products);
        if (errors.Count > 0)
        {
            var names = HomeCategories.Choices(mains).ToDictionary(c => c.Category.Id, c => c.Category.Name);
            var messages = new string?[HomeCategories.Places];
            foreach (var error in errors)
            {
                var place = places[error.Place]!;
                messages[error.Place] = Message(error, products.GetValueOrDefault(place.ProductId ?? 0)?.Name, names.GetValueOrDefault(place.CategoryId));
            }
            return View(nameof(Index), await BuildAsync(await CurrentTopBarAsync(), null, inputs, messages, await _picks.HomePlacesAsync() != null));
        }

        await _picks.SaveHomeAsync(places.OfType<HomePlace>().ToList());
        TempData["MenuNotice"] = _l[places.Any(p => p != null) ? "AdminMenu_HomeSaved" : "AdminMenu_HomeEmptied"].ToString();
        return Redirect(Url.Action(nameof(Index)) + "#home-categories");
    }

    private async Task<int?[]> CurrentTopBarAsync()
    {
        var bar = await _navigation.GetCategoriesAsync();
        return Enumerable.Range(0, ShopMenu.TopBar).Select(i => (int?)bar.ElementAtOrDefault(i)?.Id).ToArray();
    }

    private async Task<AdminShopMenuViewModel> BuildAsync(IReadOnlyList<int?> topBar, IReadOnlyList<string?>? topBarErrors,
        IReadOnlyList<AdminHomePlaceInput> home, IReadOnlyList<string?>? homeErrors, bool homeSaved)
    {
        var mains = await _navigation.GetAllCategoriesAsync();
        var products = await _picks.ProductsAsync(home.Select(h => h.ProductId).OfType<int>());
        // What each card shows now, for the small picture beside its place
        var photos = (await _picks.HomeCardsAsync()).ToDictionary(c => c.Id, c => c.PhotoUrl);

        return new AdminShopMenuViewModel
        {
            Mains = mains.Select(m => new AdminMenuChoice(m.Id, m.Name)).ToList(),
            HomeChoices = HomeCategories.Choices(mains).Select(c => new AdminMenuChoice(c.Category.Id, Label(c.Category, c.Main))).ToList(),
            TopBar = Places(topBar.ToArray(), ShopMenu.TopBar),
            TopBarErrors = topBarErrors ?? new string?[ShopMenu.TopBar],
            Home = Enumerable.Range(0, HomeCategories.Places).Select(i =>
            {
                var input = home.ElementAtOrDefault(i);
                var product = input?.ProductId is int id ? products.GetValueOrDefault(id) : null;
                var photo = input?.CategoryId is int categoryId ? photos.GetValueOrDefault(categoryId) : null;
                return new AdminHomePlaceRow(input?.CategoryId, product?.Id, product?.Name, photo, homeErrors?.ElementAtOrDefault(i));
            }).ToList(),
            HomeSaved = homeSaved,
        };
    }

    private static string Label(NavCategoryViewModel category, NavCategoryViewModel? main) =>
        main == null ? category.Name : $"{main.Name} › {category.Name}";

    private static int?[] Places(int?[]? posted, int count) =>
        Enumerable.Range(0, count).Select(i => posted != null && i < posted.Length ? posted[i] : null).ToArray();

    private static List<AdminHomePlaceInput> Inputs(IReadOnlyList<HomePlace>? saved) =>
        saved?.Select(p => new AdminHomePlaceInput { CategoryId = p.CategoryId, ProductId = p.ProductId }).ToList() ?? new();

    private string Message(PickError error, string? product = null, string? category = null) => error.Problem switch
    {
        PickProblem.Twice => string.Format(_l["AdminMenu_Twice"], error.FirstPlace + 1),
        PickProblem.ProductUnavailable => _l["AdminMenu_ProductUnavailable"],
        PickProblem.ProductElsewhere => string.Format(_l["AdminMenu_ProductElsewhere"], product, category),
        _ => _l["AdminMenu_Unknown"],
    };
}
