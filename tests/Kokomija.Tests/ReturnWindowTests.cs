using Kokomija.Entity;
using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class ReturnWindowTests
{
    private static readonly DateTime Noon = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("pending")]
    [InlineData("processing")]
    [InlineData("cancelled")]
    [InlineData(null)]
    public void An_order_that_has_not_left_is_cancelled_not_returned(string? status) =>
        Assert.False(ReturnWindow.Check(status, null).Open);

    [Fact]
    public void A_parcel_on_its_way_stays_open_with_no_clock_running() =>
        Assert.Equal(new ReturnChance(true, null), ReturnWindow.Check("shipped", null));

    [Fact]
    public void A_delivery_staff_never_recorded_can_not_close_the_right() =>
        Assert.Equal(new ReturnChance(true, null), ReturnWindow.Check("delivered", null));

    [Theory]
    [InlineData(0, 14)]
    [InlineData(1, 13)]
    [InlineData(13, 1)]
    [InlineData(14, 0)]
    public void The_days_run_from_delivery_and_the_last_one_counts(int daysLater, int left) =>
        Assert.Equal(new ReturnChance(true, left), ReturnWindow.Check("delivered", Noon, Noon.AddDays(daysLater)));

    [Fact]
    public void The_day_after_the_last_one_it_is_closed() =>
        Assert.False(ReturnWindow.Check("delivered", Noon, Noon.AddDays(15)).Open);

    [Fact]
    public void Days_are_counted_in_polish_time_not_utc()
    {
        // 23:30 UTC on the 1st is already the 2nd in Warsaw, so day 14 is the 16th there
        var delivered = new DateTime(2026, 11, 1, 23, 30, 0, DateTimeKind.Utc);
        Assert.Equal(0, ReturnWindow.Check("delivered", delivered, new DateTime(2026, 11, 16, 22, 59, 0, DateTimeKind.Utc)).DaysLeft);
        Assert.False(ReturnWindow.Check("delivered", delivered, new DateTime(2026, 11, 16, 23, 1, 0, DateTimeKind.Utc)).Open);
    }

    private static Order Order(decimal total, decimal shipping, params decimal[] lines)
    {
        var order = new Order { TotalAmount = total, ShippingCost = shipping };
        for (var i = 0; i < lines.Length; i++)
            order.OrderItems.Add(new OrderItem { Id = i + 1, TotalPrice = lines[i] });
        return order;
    }

    [Fact]
    public void Without_a_discount_a_line_costs_what_it_says()
    {
        var order = Order(115m, 15m, 60m, 40m);
        Assert.Equal(60m, ReturnMoney.PaidForLine(order, 1));
        Assert.Equal(40m, ReturnMoney.PaidForLine(order, 2));
    }

    [Fact]
    public void A_discount_is_shared_so_nobody_gets_back_more_than_they_paid()
    {
        var order = Order(105m, 15m, 60m, 40m); // 10 zł off the goods
        Assert.Equal(54m, ReturnMoney.PaidForLine(order, 1));
        Assert.Equal(36m, ReturnMoney.PaidForLine(order, 2));
    }

    [Fact]
    public void The_lines_always_add_up_to_the_goods_paid()
    {
        var order = Order(10m, 0m, 1m, 1m, 1m); // 3,33 + 3,34 + 3,33
        Assert.Equal(10m, ReturnMoney.PaidForLine(order, 1) + ReturnMoney.PaidForLine(order, 2) + ReturnMoney.PaidForLine(order, 3));
    }

    [Fact]
    public void Delivery_comes_back_only_with_the_last_of_the_order()
    {
        var order = Order(115m, 15m, 60m, 40m);
        Assert.Equal(60m, ReturnMoney.Suggest(order, 1, false, 15m));
        Assert.Equal(55m, ReturnMoney.Suggest(order, 2, true, 15m));
    }

    [Fact]
    public void A_dearer_delivery_comes_back_only_up_to_the_cheapest_option()
    {
        var order = Order(130m, 30m, 100m);
        Assert.Equal(115m, ReturnMoney.Suggest(order, 1, true, 15m));
    }

    [Fact]
    public void The_suggestion_never_passes_what_is_left_to_refund()
    {
        var order = Order(115m, 15m, 100m);
        order.RefundedAmount = 50m;
        Assert.Equal(65m, ReturnMoney.Suggest(order, 1, true, 15m));
    }

    private static Order Bought(decimal paid, int pieces)
    {
        var order = new Order { TotalAmount = paid };
        order.OrderItems.Add(new OrderItem { Id = 1, TotalPrice = paid, Quantity = pieces });
        return order;
    }

    [Fact]
    public void Some_pieces_cost_their_share_of_the_line() =>
        Assert.Equal(20m, ReturnMoney.PaidForPieces(Bought(40m, 4), 1, 2));

    [Fact]
    public void Pieces_sent_back_in_goes_add_up_to_the_line()
    {
        var order = Bought(10m, 3);
        var first = ReturnMoney.PaidForPieces(order, 1, 1);
        var rest = ReturnMoney.PaidForPieces(order, 1, 2, alreadyBack: 1);
        Assert.Equal(10m, first + rest);
    }

    [Fact]
    public void Pieces_can_never_pay_more_than_the_line() =>
        Assert.Equal(10m, ReturnMoney.PaidForPieces(Bought(40m, 4), 1, 9, alreadyBack: 3));

    [Fact]
    public void Part_of_a_line_brings_no_delivery_until_the_last_piece()
    {
        var order = Bought(115m, 4);
        order.ShippingCost = 15m;
        Assert.Equal(50m, ReturnMoney.Suggest(order, 1, false, 15m, pieces: 2));
        Assert.Equal(65m, ReturnMoney.Suggest(order, 1, true, 15m, pieces: 2, alreadyBack: 2));
    }
}
