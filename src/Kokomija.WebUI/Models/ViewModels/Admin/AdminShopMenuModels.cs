namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>One home place as the form posts it: Home[i].CategoryId and Home[i].ProductId.</summary>
    public class AdminHomePlaceInput
    {
        public int? CategoryId { get; set; }
        public int? ProductId { get; set; }
    }

    /// <summary>A category in a place's list: "Damskie", or "Damskie › Bluzki" for a subcategory.</summary>
    public record AdminMenuChoice(int Id, string Name);

    /// <summary>A home place on the page: what is chosen, the favourite's name for the picker, and the photo its card shows now.</summary>
    public record AdminHomePlaceRow(int? CategoryId, int? ProductId, string? ProductName, string? PhotoUrl, string? Error);

    /// <summary>Treści na stronie → Menu i kategorie (AdminShopMenuController).</summary>
    public class AdminShopMenuViewModel
    {
        /// <summary>What a top bar place can be: the main categories the shop shows.</summary>
        public IReadOnlyList<AdminMenuChoice> Mains { get; init; } = Array.Empty<AdminMenuChoice>();

        /// <summary>What a home place can be: the main categories and, under each, its subcategories.</summary>
        public IReadOnlyList<AdminMenuChoice> HomeChoices { get; init; } = Array.Empty<AdminMenuChoice>();

        /// <summary>The top bar's places (ShopMenu.TopBar of them), each a category id or empty.</summary>
        public IReadOnlyList<int?> TopBar { get; init; } = Array.Empty<int?>();

        public IReadOnlyList<string?> TopBarErrors { get; init; } = Array.Empty<string?>();

        /// <summary>The home page's places (HomeCategories.Places of them).</summary>
        public IReadOnlyList<AdminHomePlaceRow> Home { get; init; } = Array.Empty<AdminHomePlaceRow>();

        /// <summary>The owner saved the home places at least once; until then every main category shows.</summary>
        public bool HomeSaved { get; init; }
    }
}
