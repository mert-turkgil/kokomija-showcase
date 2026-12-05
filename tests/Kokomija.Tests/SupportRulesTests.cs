using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class SupportRulesTests
{
    private static readonly DateTime Opened = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, 14)]      // just opened
    [InlineData(1, 13)]
    [InlineData(13, 1)]      // the last full day
    [InlineData(14, 0)]      // the day it runs out
    [InlineData(15, -1)]     // overdue
    public void A_complaint_counts_down_from_14_days(int daysGone, int daysLeft) =>
        Assert.Equal(daysLeft, SupportCategories.DaysLeft(Opened, Opened.AddDays(daysGone)));

    [Fact]
    public void Part_of_a_day_does_not_shorten_the_deadline() =>
        Assert.Equal(14, SupportCategories.DaysLeft(Opened, Opened.AddHours(23)));

    [Fact]
    public void A_complaint_is_a_category_customers_can_pick() =>
        Assert.Contains(SupportCategories.Complaint, SupportCategories.All);
}
