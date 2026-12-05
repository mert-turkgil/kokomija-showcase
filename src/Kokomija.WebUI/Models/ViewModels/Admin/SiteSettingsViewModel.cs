using Kokomija.Services;

namespace Kokomija.Models.ViewModels.Admin
{
    public class AdminSettingsViewModel
    {
        public bool IsClosed { get; set; }
        public bool ByDeveloper { get; set; }
        public string? Reason { get; set; }
        public string? ClosedBy { get; set; }
        public DateTime? ReopenAt { get; set; }
        public string ContactEmail { get; set; } = string.Empty;
        public string BaseUrl { get; set; } = string.Empty;
        public int[] ReopenChoices { get; set; } = Array.Empty<int>();

        /// <summary>Test or real payments, how much of the shop Stripe has, and the last full sync.</summary>
        public Kokomija.Services.StripeSyncStatus? Stripe { get; set; }
    }

    public class AdminTranslationsViewModel
    {
        public string? Query { get; set; }
        public string? File { get; set; }
        public int Total { get; set; }
        public int Page { get; set; }
        public int Pages { get; set; }
        public int KeyCount { get; set; }
        public List<TranslationFileInfo> Files { get; set; } = new();
        public List<TranslationKeyInfo> Rows { get; set; } = new();

        /// <summary>"File|Key" of the texts changed in the panel (kept in the database).</summary>
        public IReadOnlySet<string> Changed { get; set; } = new HashSet<string>();
    }
}
