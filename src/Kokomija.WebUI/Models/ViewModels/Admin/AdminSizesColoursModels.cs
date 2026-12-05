namespace Kokomija.Models.ViewModels.Admin
{
    public record AdminSizeRow(int Id, string Name, bool IsActive, int Used);

    /// <param name="Used">Product variants in this colour: a colour in use can be hidden, never deleted.</param>
    public record AdminColourRow(int Id, string NamePl, string NameEn, string Hex, bool IsActive, int Used);

    public class AdminSizesColoursViewModel
    {
        public List<AdminSizeRow> Sizes { get; set; } = new();
        public List<AdminColourRow> Colours { get; set; } = new();
    }

    public class AdminSizeFormViewModel
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public class AdminColourFormViewModel
    {
        public int? Id { get; set; }
        public string? NamePl { get; set; }
        public string? NameEn { get; set; }
        public string? Hex { get; set; } = "#2C5F7E";
        public Dictionary<string, string> Errors { get; set; } = new();
    }
}
