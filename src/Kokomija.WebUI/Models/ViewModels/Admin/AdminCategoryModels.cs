namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>The category tree as staff see it: main categories with their subcategories and real product counts.</summary>
    public class AdminCategoriesViewModel
    {
        public List<AdminCategoryRow> Categories { get; set; } = new();

        /// <summary>The main categories the shop's top bar shows now, in order.</summary>
        public List<string> TopBar { get; set; } = new();
    }

    /// <param name="Products">Products in this category, its subcategories included.</param>
    /// <param name="InTopBar">A main category the shop's top bar shows now.</param>
    public record AdminCategoryRow(int Id, string Name, string? PhotoUrl, int Products, bool IsActive, bool ShowInNavbar,
        bool HasEnglish, List<AdminCategoryRow> Children, bool InTopBar = false);

    /// <summary>The one form for adding and changing a category. Polish is what staff type; the rest follows.</summary>
    public class AdminCategoryFormViewModel
    {
        public int? Id { get; set; }
        public string NamePl { get; set; } = string.Empty;
        public string? DescriptionPl { get; set; }
        public string? NameEn { get; set; }
        public string? DescriptionEn { get; set; }
        public int? ParentId { get; set; }
        public bool ShowInNavbar { get; set; } = true;
        public bool IsActive { get; set; } = true;
        public string? PhotoUrl { get; set; }
        public bool HasChildren { get; set; }
        public List<DraftCategoryOption> Parents { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }
}
