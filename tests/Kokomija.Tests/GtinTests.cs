using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class GtinTests
{
    [Theory]
    [InlineData("5901234123457")]  // GS1's own EAN-13 example
    [InlineData("4006381333931")]
    [InlineData("96385074")]       // EAN-8
    [InlineData("036000291452")]   // UPC-A
    [InlineData("10012345678902")] // GTIN-14
    public void Real_codes_pass(string code) => Assert.True(Gtin.IsValid(code));

    [Theory]
    [InlineData("5901234123458")]  // last digit typed wrong
    [InlineData("5901234123475")]  // two digits swapped
    [InlineData("590123412345")]   // one digit missing: 12 digits, wrong as a UPC
    [InlineData("59012341234577")] // one too many
    [InlineData("590123412345A")]
    [InlineData("５９０１２３４１２３４５７")] // full-width digits from a pasted document
    [InlineData("")]
    [InlineData(null)]
    public void Slips_are_caught(string? code) => Assert.False(Gtin.IsValid(code));

    [Fact]
    public void The_check_digit_is_worked_out_from_the_rest() => Assert.Equal(7, Gtin.CheckDigit("590123412345"));

    [Theory]
    [InlineData(" 590 1234 12345 7 ", "5901234123457")]
    [InlineData("590-1234-12345-7", "5901234123457")]
    [InlineData("   ", null)]
    public void Pasted_codes_lose_spaces_and_dashes(string input, string? expected) => Assert.Equal(expected, Gtin.Clean(input));
}
