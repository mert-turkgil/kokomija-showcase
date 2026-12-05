namespace Kokomija.Models.ViewModels;

/// <summary>
/// The FAQ, built from the shop's real rules: delivery rates and pack sizes from the database, the VIP ladder
/// (VipTiers), the 14-day returns and the shop inbox. It replaced template text with false claims.
/// </summary>
public class FAQViewModel
{
    public string MetaTitle { get; set; } = string.Empty;
    public string MetaDescription { get; set; } = string.Empty;
    public string MetaKeywords { get; set; } = string.Empty;
    public string CanonicalUrl { get; set; } = string.Empty;

    public IReadOnlyList<FaqGroup> Groups { get; set; } = Array.Empty<FaqGroup>();
    public IReadOnlyList<FaqRate> Rates { get; set; } = Array.Empty<FaqRate>();
    public string ContactEmail { get; set; } = string.Empty;
}

public record FaqGroup(string Id, string Title, string Icon, IReadOnlyList<FaqItem> Items);

/// <param name="ShowRates">The delivery answer, which also shows the rate table.</param>
public record FaqItem(string Id, string Question, string Answer, bool ShowRates = false);

public record FaqRate(string Name, decimal Price, decimal? FreeFrom, int MinDays, int MaxDays, bool PolandOnly);
