using Kokomija.Models.ViewModels.Listing;
using Xunit;

namespace Kokomija.Tests;

/// <summary>"Tylko promocje" and the Promocje page in the listing's addresses: every state stays a shareable link.</summary>
public class ListingSaleTests
{
    private static ProductListingViewModel Model(ListingKind kind = ListingKind.All, bool sale = false, string? sort = null) => new()
    {
        Kind = kind,
        Query = new ProductListingQuery { Sale = sale, Size = new() { 3 }, Sort = sort }
    };

    [Fact]
    public void Only_sale_is_a_filter_kept_in_every_link_and_removed_by_its_chip()
    {
        var model = Model(sale: true, sort: "discount");

        Assert.True(model.Query.HasFilters);
        Assert.True(model.OnlySale);
        Assert.Equal("/pl/produkty?size=3&sale=true&sort=discount&page=2", model.Url("/pl/produkty", page: 2));
        Assert.Equal("/pl/produkty?size=3&sort=discount", model.Url("/pl/produkty", "sale", ""));
        Assert.Equal("/pl/produkty?sort=discount", model.Url("/pl/produkty", clear: true));
    }

    [Fact]
    public void The_promocje_page_is_on_sale_without_the_choice()
    {
        var page = Model(ListingKind.Sale);
        Assert.True(page.OnlySale);           // "Największa obniżka" is offered
        Assert.False(page.Query.Sale);        // and no "Tylko promocje" chip is needed: the page itself is the choice
        Assert.False(Model().OnlySale);
    }
}
