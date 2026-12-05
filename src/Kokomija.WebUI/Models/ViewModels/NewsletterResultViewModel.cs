namespace Kokomija.Models.ViewModels
{
    /// <summary>
    /// The one page a newsletter or wishlist-alert link lands on. With a token it asks before turning anything off
    /// (mail scanners follow links); with <see cref="Topics"/> it lets a subscriber choose what they get first.
    /// </summary>
    public record NewsletterResultViewModel(
        string Title,
        string Lead,
        string Mark,
        string Icon,
        string? UnsubscribeToken = null,
        string Controller = "Newsletter",
        string Action = "Unsubscribe",
        string? Confirm = null,
        string? Keep = null,
        NewsletterTopicsViewModel? Topics = null);

    /// <summary>What a subscriber gets now, for the choose-what-you-get form.</summary>
    public record NewsletterTopicsViewModel(bool Discounts, bool Products, bool Articles);
}
