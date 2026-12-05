using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class OrderCancellationTests
{
    [Theory]
    [InlineData("pending", true)]
    [InlineData("processing", true)]
    [InlineData("shipped", false)]
    [InlineData("delivered", false)]
    [InlineData("cancelled", false)]
    [InlineData(null, false)]
    public void Only_an_order_that_has_not_left_can_be_cancelled(string? status, bool can) =>
        Assert.Equal(can, OrderCancellation.CanCancel(status));
}
