using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class HomeDoorsTests
{
    private sealed record Cat(int Id);

    private static readonly IReadOnlyList<Cat> Menu = new[] { new Cat(10), new Cat(20), new Cat(30), new Cat(40) };

    private static int[] Pick(IReadOnlyList<Cat> menu, int first, int second) =>
        HomeDoors.Pick(menu, c => c.Id, first, second).Select(c => c.Id).ToArray();

    [Fact]
    public void With_no_choice_the_first_two_menu_categories_are_the_doors() => Assert.Equal(new[] { 10, 20 }, Pick(Menu, 0, 0));

    [Fact]
    public void The_owners_choice_decides_and_keeps_its_order() => Assert.Equal(new[] { 40, 20 }, Pick(Menu, 40, 20));

    [Fact]
    public void A_choice_that_left_the_menu_gives_its_place_to_the_first_free_category()
    {
        Assert.Equal(new[] { 10, 30 }, Pick(Menu, 99, 30));
        Assert.Equal(new[] { 30, 10 }, Pick(Menu, 30, 99));
    }

    [Fact]
    public void One_door_chosen_leaves_the_other_to_the_menu()
    {
        Assert.Equal(new[] { 20, 10 }, Pick(Menu, 20, 0));
        Assert.Equal(new[] { 20, 10 }, Pick(Menu, 0, 10));
        Assert.Equal(new[] { 10, 20 }, Pick(Menu, 10, 0));
    }

    [Fact]
    public void The_same_category_never_takes_both_doors() => Assert.Equal(new[] { 30, 10 }, Pick(Menu, 30, 30));

    [Fact]
    public void A_short_menu_gives_fewer_doors()
    {
        Assert.Equal(new[] { 10 }, Pick(new[] { new Cat(10) }, 10, 10));
        Assert.Empty(Pick(Array.Empty<Cat>(), 1, 2));
    }
}
