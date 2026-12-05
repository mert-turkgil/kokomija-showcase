using Kokomija.Entity;
using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class ShopMoneyTests
{
    private static Order Paid(decimal total, decimal vat = 0, decimal refunded = 0, string status = "paid") =>
        new() { TotalAmount = total, TaxAmount = vat, RefundedAmount = refunded, PaymentStatus = status };

    [Fact]
    public void A_full_refund_comes_off_once()
    {
        var result = ShopMoney.Summarise(new[] { Paid(100), Paid(50, refunded: 50, status: "refunded") });

        Assert.Equal(150m, result.Sales);
        Assert.Equal(50m, result.Refunds);
        Assert.Equal(100m, result.Kept);
    }

    [Fact]
    public void A_partial_refund_keeps_the_rest()
    {
        var result = ShopMoney.Summarise(new[] { Paid(100, refunded: 30) });

        Assert.Equal(70m, result.Kept);
    }

    [Fact]
    public void Vat_follows_the_money_kept()
    {
        var result = ShopMoney.Summarise(new[] { Paid(123, vat: 23, refunded: 61.5m) });

        Assert.Equal(11.5m, result.Vat);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("failed")]
    public void Unpaid_orders_do_not_count(string status)
    {
        var result = ShopMoney.Summarise(new[] { Paid(100, status: status) });

        Assert.Equal(0, result.Orders);
        Assert.Equal(0m, result.Sales);
    }

    [Fact]
    public void An_empty_period_is_zero_not_an_error()
    {
        var result = ShopMoney.Summarise(Array.Empty<Order>());

        Assert.Equal(0m, result.AverageOrder);
    }
}
