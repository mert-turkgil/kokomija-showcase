using Kokomija.Services;

namespace Kokomija.Tests;

public class ShippingPolicyTests
{
    [Theory]
    [InlineData("99.99", "12.99")]   // just under the threshold: the rate
    [InlineData("100.00", "0")]      // at the threshold: free
    [InlineData("250.00", "0")]
    public void Delivery_is_free_from_the_rates_threshold(string orderValue, string expected)
    {
        var cost = ShippingPolicy.Cost(12.99m, freeThreshold: 100m, decimal.Parse(orderValue, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), cost);
    }

    [Fact]
    public void A_rate_without_a_threshold_is_never_free()
    {
        Assert.Equal(29.99m, ShippingPolicy.Cost(29.99m, freeThreshold: null, orderValue: 10_000m));
        Assert.False(ShippingPolicy.IsFree(null, 10_000m));
    }

    [Fact]
    public void Remaining_amount_counts_down_to_the_threshold()
    {
        Assert.Equal(40.30m, ShippingPolicy.RemainingForFree(100m, 59.70m));
        Assert.Equal(0m, ShippingPolicy.RemainingForFree(100m, 120m));
        Assert.Equal(0m, ShippingPolicy.RemainingForFree(null, 20m));
    }
}
