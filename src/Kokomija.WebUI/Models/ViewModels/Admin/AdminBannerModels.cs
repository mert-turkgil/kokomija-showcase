namespace Kokomija.Models.ViewModels.Admin
{
    public record AdminDoorPhotoRow(int CategoryId, string Name, string? PhotoUrl);

    /// <summary>A menu category a door can show.</summary>
    public record AdminDoorChoice(int CategoryId, string Name);

    /// <summary>A request sent to the developer, as the wardrobe page and the developer page list it.</summary>
    public record AdminDevRequestRow(int Id, string Details, string RequestedBy, DateTime CreatedAt, DateTime? DoneAt);

    /// <summary>The home page wardrobes (AdminBannerController.Doors): their categories, what hangs in each, their photos.</summary>
    public class AdminDoorPhotosViewModel
    {
        public IReadOnlyList<AdminDoorPhotoRow> Doors { get; set; } = Array.Empty<AdminDoorPhotoRow>();

        /// <summary>What the two selects offer; the form shows only when there are at least two.</summary>
        public IReadOnlyList<AdminDoorChoice> Choices { get; set; } = Array.Empty<AdminDoorChoice>();

        /// <summary>What hangs in each wardrobe, in door order (WardrobeItems: one to three 3D objects).</summary>
        public IReadOnlyList<IReadOnlyList<Kokomija.Services.WardrobeItem>> Items { get; set; } = Array.Empty<IReadOnlyList<Kokomija.Services.WardrobeItem>>();

        /// <summary>Requests for a new 3D object sent from this page, newest first.</summary>
        public IReadOnlyList<AdminDevRequestRow> Requests { get; set; } = Array.Empty<AdminDevRequestRow>();
    }

    /// <summary>The developer's list of requests from the shop (AdminDeveloperController.Requests).</summary>
    public class AdminDevRequestsViewModel
    {
        public IReadOnlyList<AdminDevRequestRow> Requests { get; set; } = Array.Empty<AdminDevRequestRow>();
    }

    /// <summary>
    /// "Zdjęcia na stronie głównej" (AdminBannerController.Index): the home page from the top, the banner's slides and then the two
    /// wardrobes, each with what hangs in it and its photo; the wardrobes are changed on their own page (Doors).
    /// </summary>
    public class AdminBannerViewModel
    {
        public List<AdminBannerRow> Slides { get; set; } = new();
        public List<AdminBannerRow> Deleted { get; set; } = new();
        public IReadOnlyList<AdminDoorPhotoRow> Doors { get; set; } = Array.Empty<AdminDoorPhotoRow>();
        public IReadOnlyList<IReadOnlyList<Kokomija.Services.WardrobeItem>> DoorItems { get; set; } = Array.Empty<IReadOnlyList<Kokomija.Services.WardrobeItem>>();
    }

    /// <param name="State">shown, hidden, scheduled or ended.</param>
    public record AdminBannerRow(int Id, string Title, string? PhotoUrl, string State, DateTime? From, DateTime? To);

    /// <summary>One slide on the home page. Staff write Polish and pick where the button leads; the rest follows.</summary>
    public class AdminBannerFormViewModel
    {
        /// <summary>What the Destination select stores for a chosen page.</summary>
        public const string AllProducts = "all";
        public const string CustomAddress = "custom";
        public const string CategoryPrefix = "cat:";

        public int? Id { get; set; }
        public string TitlePl { get; set; } = string.Empty;
        public string? SubtitlePl { get; set; }
        public string? ButtonPl { get; set; }
        public string? AltPl { get; set; }
        public string? TitleEn { get; set; }
        public string? SubtitleEn { get; set; }
        public string? ButtonEn { get; set; }

        /// <summary>Empty (no link), "all", "cat:{slug}" or "custom".</summary>
        public string? Destination { get; set; }
        public string? CustomUrl { get; set; }

        public DateTime? ShowFrom { get; set; }
        public DateTime? ShowTo { get; set; }
        public bool IsActive { get; set; } = true;

        public string? PhotoUrl { get; set; }
        public string? PhonePhotoUrl { get; set; }
        public List<AdminBannerDestination> Categories { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public record AdminBannerDestination(string Slug, string Label);
}
