using Kokomija.Services;

namespace Kokomija.Tests;

public class SlugTests
{
    [Theory]
    [InlineData("Majtki damskie bawełniane – 6 szt.", "majtki-damskie-bawelniane-6-szt")]
    [InlineData("ŻÓŁTA Łódź", "zolta-lodz")]
    [InlineData("  --Hello,  World!-- ", "hello-world")]
    [InlineData("", "")]
    public void Names_become_plain_addresses(string name, string slug)
    {
        Assert.Equal(slug, Slugs.From(name));
    }

    [Fact]
    public async Task A_taken_slug_gets_a_number()
    {
        var taken = new HashSet<string> { "koszulka", "koszulka-2" };
        Assert.Equal("koszulka-3", await Slugs.UniqueAsync("koszulka", s => Task.FromResult(taken.Contains(s))));
        Assert.Equal("bluza", await Slugs.UniqueAsync("bluza", s => Task.FromResult(taken.Contains(s))));
    }
}
