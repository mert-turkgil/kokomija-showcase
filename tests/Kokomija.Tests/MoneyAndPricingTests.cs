using Kokomija.Services;

namespace Kokomija.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData("9.95", 995)]
    [InlineData("56.715", 5672)]   // 59.70 × 0.95: truncation used to give 5671
    [InlineData("0.005", 1)]       // half away from zero
    [InlineData("0.004", 0)]
    [InlineData("99.50", 9950)]
    public void ToMinorUnits_rounds_half_away_from_zero(string amount, long expected)
    {
        Assert.Equal(expected, Money.ToMinorUnits(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void FromMinorUnits_is_the_inverse()
    {
        Assert.Equal(99.50m, Money.FromMinorUnits(9950));
    }
}

public class CheckoutPricingTests
{
    [Fact]
    public void Retail_shopper_pays_the_variant_price()
    {
        Assert.Equal(59.70m, CheckoutPricing.Unit(59.70m, businessPrice: 45.00m, availableForBusiness: true, businessMode: false, salePrice: null).Price);
    }

    [Fact]
    public void Business_mode_uses_the_business_price_when_the_product_offers_one()
    {
        Assert.Equal(45.00m, CheckoutPricing.Unit(59.70m, businessPrice: 45.00m, availableForBusiness: true, businessMode: true, salePrice: null).Price);
        Assert.True(CheckoutPricing.UsesBusinessPrice(45.00m, true, true));
    }

    [Theory]
    [InlineData(false, true)]  // product not offered to businesses
    [InlineData(true, false)]  // no business price set
    public void Business_mode_falls_back_to_retail(bool availableForBusiness, bool hasBusinessPrice)
    {
        decimal? businessPrice = hasBusinessPrice ? 45.00m : null;
        Assert.Equal(59.70m, CheckoutPricing.Unit(59.70m, businessPrice, availableForBusiness, businessMode: true, salePrice: null).Price);
    }

    [Theory]
    [InlineData("Bronze", "9.751")]   // 2 %
    [InlineData("Silver", "9.4525")]  // 5 %
    [InlineData("Platinum", "8.756")] // 12 %
    [InlineData("None", "9.95")]
    public void Vip_discount_follows_the_tier(string tier, string expected)
    {
        var price = CheckoutPricing.WithVipDiscount(9.95m, VipTiers.DiscountPercentage(tier));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), price);
    }

    [Theory]
    [InlineData("59.70", 6, "9.95")]
    [InlineData("99.50", 10, "9.95")]
    [InlineData("9.95", 1, "9.95")]
    public void Pack_price_per_piece(string packPrice, int packSize, string perPiece)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(decimal.Parse(perPiece, inv), CheckoutPricing.PricePerPiece(decimal.Parse(packPrice, inv), packSize));
    }
}

public class VipTierTests
{
    [Theory]
    [InlineData("0", "None")]
    [InlineData("0.01", "Bronze")]
    [InlineData("499.99", "Bronze")]
    [InlineData("500", "Silver")]
    [InlineData("1500", "Gold")]
    [InlineData("5000", "Platinum")]
    public void Tier_from_lifetime_spend(string spent, string tier)
    {
        Assert.Equal(tier, VipTiers.ForTotalSpent(decimal.Parse(spent, System.Globalization.CultureInfo.InvariantCulture)));
    }
}

public class CompanyNameMatchingTests
{
    [Theory]
    [InlineData("KOKOMIJA SPÓŁKA Z OGRANICZONĄ ODPOWIEDZIALNOŚCIĄ", "Kokomija Sp. z o.o.")]
    [InlineData("KOKOMIJA SPÓŁKA Z OGRANICZONĄ ODPOWIEDZIALNOŚCIĄ", "KOKOMIJA SP.Z O.O.")]
    [InlineData("„ŻÓŁW” SPÓŁKA AKCYJNA", "Zolw S.A.")]
    [InlineData("JAN KOWALSKI SPÓŁKA JAWNA", "Jan Kowalski sp. j.")]
    [InlineData("ABC SPÓŁKA KOMANDYTOWO-AKCYJNA", "ABC S.K.A.")]
    public void Same_company_written_differently_matches(string registry, string entered)
    {
        Assert.True(NIPValidationService.CompanyNamesMatch(entered, registry));
    }

    [Theory]
    [InlineData("KOKOMIJA SPÓŁKA Z OGRANICZONĄ ODPOWIEDZIALNOŚCIĄ", "Kokomija S.A.")]
    [InlineData("KOKOMIJA SPÓŁKA Z OGRANICZONĄ ODPOWIEDZIALNOŚCIĄ", "Kokomija Textiles Sp. z o.o.")]
    [InlineData("KOKOMIJA SPÓŁKA Z OGRANICZONĄ ODPOWIEDZIALNOŚCIĄ", "")]
    public void Different_company_does_not_match(string registry, string entered)
    {
        Assert.False(NIPValidationService.CompanyNamesMatch(entered, registry));
    }
}
