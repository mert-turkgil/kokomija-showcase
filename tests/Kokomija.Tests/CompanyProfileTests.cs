using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class CompanyProfileTests
{
    private static CompanyProfile Full => new()
    {
        LegalName = "Firma Sp. z o.o.",
        Address = "ul. Długa 1, 00-001 Warszawa",
        Nip = "5260250274",
        Phone = "+48 500 000 000"
    };

    [Fact]
    public void Nothing_is_made_up_when_empty()
    {
        var empty = new CompanyProfile();
        Assert.Equal("Kokomija", empty.DisplayName);
        Assert.Null(empty.ReturnsTo);
        Assert.Equal(new[] { "LegalName", "Address", "Nip", "Phone" }, empty.Missing);
    }

    [Fact]
    public void A_filled_in_company_lacks_nothing() => Assert.Empty(Full.Missing);

    [Fact]
    public void Blank_counts_as_missing() => Assert.Contains("Phone", (Full with { Phone = "   " }).Missing);

    [Fact]
    public void The_legal_name_replaces_the_brand() => Assert.Equal("Firma Sp. z o.o.", Full.DisplayName);

    [Fact]
    public void Returns_go_to_the_company_unless_told_otherwise()
    {
        Assert.Equal(Full.Address, Full.ReturnsTo);
        Assert.Equal("Magazyn 2", (Full with { ReturnsAddress = "Magazyn 2" }).ReturnsTo);
    }

    [Theory]
    [InlineData("5260250274", true)]
    [InlineData("5260250275", false)]
    [InlineData("1234567890", false)]
    [InlineData("526025027", false)]
    [InlineData("", false)]
    public void Nip_check_digit(string nip, bool valid) => Assert.Equal(valid, NIPValidationService.IsValidNip(nip));
}
