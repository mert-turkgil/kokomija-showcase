using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class BarcodesTests
{
    [Fact]
    public void An_ean13_is_95_modules_with_its_guards()
    {
        var bits = Barcodes.Ean13Modules("5901234123457");
        Assert.Equal(95, bits.Length);
        Assert.StartsWith("101", bits);
        Assert.EndsWith("101", bits);
        Assert.Equal("01010", bits.Substring(45, 5));
    }

    [Fact]
    public void Each_digit_takes_two_bars_and_two_spaces()
    {
        var bits = Barcodes.Ean13Modules("4006381333931");
        for (var group = 0; group < 12; group++)
        {
            var start = group < 6 ? 3 + group * 7 : 50 + (group - 6) * 7;
            var digit = bits.Substring(start, 7);
            Assert.Equal(4, digit.Zip(digit.Skip(1)).Count(p => p.First != p.Second) + 1);
        }
    }

    [Theory]
    [InlineData("5901234123457", "5901234123457")]
    [InlineData("036000291452", "0036000291452")] // UPC-A is drawn as EAN-13
    [InlineData("5901234123458", null)]           // a wrong check digit draws nothing
    [InlineData("96385074", null)]                // EAN-8 needs its own symbol
    [InlineData("10012345678902", null)]          // so does GTIN-14
    public void Only_real_13_digit_codes_are_drawn_as_ean13(string code, string? expected) =>
        Assert.Equal(expected, Barcodes.Ean13Digits(code));

    [Theory]
    [InlineData("BRIEFS-10PK-C1-S2")]
    [InlineData("ORD-20261105054621-8795")]
    [InlineData("a b~")]
    public void Every_code128_symbol_is_11_modules_wide_and_the_stop_13(string text) =>
        Assert.Equal(11 * (text.Length + 2) + 13, Barcodes.Code128Modules(text).Length);

    [Fact]
    public void The_code128_table_has_107_different_patterns_of_the_right_width()
    {
        var table = typeof(Barcodes).GetField("Code128", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null) as string[];
        Assert.Equal(107, table!.Length);
        Assert.Equal(107, table.Distinct().Count());
        Assert.All(table.Take(106), p => Assert.Equal(11, p.Sum(c => c - '0')));
        Assert.Equal(13, table[106].Sum(c => c - '0'));
    }

    [Theory]
    [InlineData("zażółć")]
    [InlineData("")]
    public void Code128_refuses_what_it_can_not_hold(string text) =>
        Assert.Throws<ArgumentException>(() => Barcodes.Code128Modules(text));

    [Fact]
    public void The_svg_escapes_its_text()
    {
        var svg = Barcodes.Code128Svg("A<B", "a<b");
        Assert.DoesNotContain("<B", svg.Replace("<rect", string.Empty).Replace("<svg", string.Empty).Replace("<text", string.Empty));
        Assert.Contains("A&lt;B", svg);
    }
}
