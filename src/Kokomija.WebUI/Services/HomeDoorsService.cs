using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Layout;

namespace Kokomija.Services
{
    /// <summary>
    /// The two wardrobes (doors) on the home page: which categories they are, and what hangs in each (WardrobeItems: at least one
    /// 3D object, then the category's photo in a frame when it has one). The owner chooses both in Szafy na stronie głównej; until
    /// then, or when a chosen category has left the menu, the first menu categories take the free places, and each wardrobe holds
    /// the default object.
    /// </summary>
    public interface IHomeDoorsService
    {
        /// <summary>The doors in order: left then right (on a phone, top then bottom). Fewer than two when the menu is that short.</summary>
        Task<IReadOnlyList<NavCategoryViewModel>> GetAsync();

        /// <summary>What a door can be: the categories in the shop's menu.</summary>
        Task<IReadOnlyList<NavCategoryViewModel>> ChoicesAsync();

        /// <summary>False when the two are the same or one isn't in the menu; nothing is saved then.</summary>
        Task<bool> SaveAsync(int first, int second);

        /// <summary>What hangs in each wardrobe, in door order (0 = the first). Always two lists, each with at least one object.</summary>
        Task<IReadOnlyList<IReadOnlyList<WardrobeItem>>> ItemsAsync();

        /// <summary>False when the door doesn't exist or no valid object is left (nothing is saved then).</summary>
        Task<bool> SaveItemsAsync(int door, IEnumerable<WardrobeItem?> items);
    }

    public class HomeDoorsService : IHomeDoorsService
    {
        private const string Category = "Home";
        private static readonly string[] Keys = { "Home.Door1CategoryId", "Home.Door2CategoryId" };
        private static readonly string[] ItemKeys = { "Home.Door1Items", "Home.Door2Items" };

        private readonly IUnitOfWork _unitOfWork;
        private readonly IStorefrontNavigationService _navigation;
        private readonly ICatalogueCache _catalogue;

        public HomeDoorsService(IUnitOfWork unitOfWork, IStorefrontNavigationService navigation, ICatalogueCache catalogue)
        {
            _unitOfWork = unitOfWork;
            _navigation = navigation;
            _catalogue = catalogue;
        }

        public Task<IReadOnlyList<NavCategoryViewModel>> ChoicesAsync() => _navigation.GetCategoriesAsync();

        public async Task<IReadOnlyList<NavCategoryViewModel>> GetAsync()
        {
            var menu = await _navigation.GetCategoriesAsync();
            var chosen = (await SettingsAsync()).Chosen;
            return HomeDoors.Pick(menu, c => c.Id, chosen[0], chosen[1]);
        }

        public async Task<IReadOnlyList<IReadOnlyList<WardrobeItem>>> ItemsAsync()
        {
            var stored = (await SettingsAsync()).Items;
            return stored.Select((json, door) => WardrobeItems.Parse(json, door)).ToList();
        }

        public async Task<bool> SaveAsync(int first, int second)
        {
            var menu = await _navigation.GetCategoriesAsync();
            if (first == second || menu.All(c => c.Id != first) || menu.All(c => c.Id != second)) return false;

            var values = new[] { first, second };
            for (var i = 0; i < Keys.Length; i++)
                await SetAsync(Keys[i], values[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
            await _unitOfWork.SaveChangesAsync();
            return true;
        }

        public async Task<bool> SaveItemsAsync(int door, IEnumerable<WardrobeItem?> items)
        {
            if (door < 0 || door >= ItemKeys.Length) return false;
            var clean = WardrobeItems.Clean(items);
            if (clean == null) return false;

            await SetAsync(ItemKeys[door], WardrobeItems.Serialize(clean));
            await _unitOfWork.SaveChangesAsync();
            return true;
        }

        // The owner's choices, kept with the catalogue's version (saving a site setting moves it on)
        private Task<DoorSettings> SettingsAsync() =>
            _catalogue.GetAsync("home:doors", async () =>
            {
                var rows = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == Category)).ToDictionary(s => s.Key, s => s.Value);
                var chosen = Keys.Select(key => rows.TryGetValue(key, out var value) && int.TryParse(value, out var id) ? id : 0).ToArray();
                var items = ItemKeys.Select(key => rows.GetValueOrDefault(key)).ToArray();
                return new DoorSettings(chosen, items);
            });

        private async Task SetAsync(string key, string value)
        {
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == Category && s.Key == key)).FirstOrDefault();
            if (row != null) row.Value = value;
            else await _unitOfWork.SiteSettings.AddAsync(new SiteSetting { Key = key, Value = value, Category = Category });
        }

        private sealed record DoorSettings(int[] Chosen, string?[] Items);
    }
}
