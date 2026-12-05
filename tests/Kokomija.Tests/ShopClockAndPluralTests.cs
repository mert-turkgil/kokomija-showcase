using Kokomija.Services;

namespace Kokomija.Tests;

public class ShopClockAndPluralTests
{
    [Theory]
    [InlineData(1, "One")]
    [InlineData(2, "Few")]
    [InlineData(4, "Few")]
    [InlineData(5, "Many")]
    [InlineData(0, "Many")]
    [InlineData(12, "Many")]   // 12–14 take the "many" form
    [InlineData(14, "Many")]
    [InlineData(22, "Few")]
    [InlineData(101, "Many")]
    [InlineData(112, "Many")]
    [InlineData(124, "Few")]
    public void Polish_counts_take_three_forms(int count, string form)
    {
        Assert.Equal(form, Plurals.Form(count, "pl"));
    }

    [Theory]
    [InlineData(1, "One")]
    [InlineData(2, "Many")]
    [InlineData(0, "Many")]
    public void English_counts_take_two_forms(int count, string form)
    {
        Assert.Equal(form, Plurals.Form(count, "en"));
    }

    [Fact]
    public void The_shop_day_starts_at_midnight_in_Poland()
    {
        // 2026-07-15 21:30 UTC is already 23:30 in Warsaw (summer time, UTC+2): the day began at 22:00 UTC the day before
        Assert.Equal(new DateTime(2026, 7, 14, 22, 0, 0), ShopClock.TodayStartUtc(new DateTime(2026, 7, 15, 21, 30, 0, DateTimeKind.Utc)));

        // 2026-01-15 23:30 UTC is 00:30 on the 16th in Warsaw (winter time, UTC+1)
        Assert.Equal(new DateTime(2026, 1, 15, 23, 0, 0), ShopClock.TodayStartUtc(new DateTime(2026, 1, 15, 23, 30, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void The_shop_month_starts_on_the_first_in_Poland()
    {
        // 31 May 22:30 UTC is already 1 June in Warsaw
        Assert.Equal(new DateTime(2026, 5, 31, 22, 0, 0), ShopClock.MonthStartUtc(new DateTime(2026, 5, 31, 22, 30, 0, DateTimeKind.Utc)));
    }
}
