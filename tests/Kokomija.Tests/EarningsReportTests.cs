using Kokomija.Entity;
using Kokomija.Services;

namespace Kokomija.Tests;

/// <summary>
/// The developer's earnings reports: which period is due (Polish time, once each), and what it earned, counted as the developer
/// page counts it, in PLN. The November 2026 report went out as "$0.96" with its template's {{#if}} showing; this is the rule now.
/// </summary>
public class EarningsReportTests
{
    // 1 December 2026, 10:30 in Warsaw (09:30 UTC, winter time)
    private static readonly DateTime FirstOfDecember = new(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void The_month_before_runs_from_polish_midnight_to_polish_midnight()
    {
        var period = EarningsReport.Previous(ReportCadence.Monthly, FirstOfDecember);
        Assert.Equal("month:2026-11", period.Key);
        Assert.Equal(new DateTime(2026, 10, 31, 23, 0, 0), period.StartUtc);   // 1 November 00:00 in Warsaw
        Assert.Equal(new DateTime(2026, 11, 30, 23, 0, 0), period.EndUtc);     // 1 December 00:00 in Warsaw
        Assert.Equal("November 2026", EarningsReport.Name(period));
    }

    [Fact]
    public void A_day_and_a_week_are_the_last_finished_ones()
    {
        var day = EarningsReport.Previous(ReportCadence.Daily, FirstOfDecember);
        Assert.Equal("day:2026-11-30", day.Key);
        Assert.Equal("30 November 2026", EarningsReport.Name(day));

        // 1 December 2026 is a Tuesday: last week is Monday 23 to Sunday 29 November
        var week = EarningsReport.Previous(ReportCadence.Weekly, FirstOfDecember);
        Assert.Equal("week:2026-11-23", week.Key);
        Assert.Equal("23–29 November 2026", EarningsReport.Name(week));
        Assert.Equal(TimeSpan.FromDays(7), week.EndUtc - week.StartUtc);
    }

    [Fact]
    public void A_week_across_the_clock_change_still_ends_at_polish_midnight()
    {
        // Summer time ended on Sunday 25 October 2026: that week is an hour longer
        var week = EarningsReport.Previous(ReportCadence.Weekly, new DateTime(2026, 10, 27, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal("week:2026-10-19", week.Key);
        Assert.Equal(new DateTime(2026, 10, 18, 22, 0, 0), week.StartUtc);
        Assert.Equal(new DateTime(2026, 10, 25, 23, 0, 0), week.EndUtc);
        Assert.Equal("19–25 October 2026", EarningsReport.Name(week));
    }

    [Fact]
    public void The_period_before_is_the_one_compared_with()
    {
        Assert.Equal("month:2026-10", EarningsReport.Before(EarningsReport.Previous(ReportCadence.Monthly, FirstOfDecember)).Key);
        Assert.Equal("week:2026-11-16", EarningsReport.Before(EarningsReport.Previous(ReportCadence.Weekly, FirstOfDecember)).Key);
        Assert.Equal("day:2026-11-29", EarningsReport.Before(EarningsReport.Previous(ReportCadence.Daily, FirstOfDecember)).Key);
    }

    [Fact]
    public void A_report_goes_once_and_not_before_nine_in_poland()
    {
        var period = EarningsReport.Previous(ReportCadence.Monthly, FirstOfDecember);
        Assert.True(EarningsReport.Due(period, FirstOfDecember, "month:2026-10"));
        Assert.True(EarningsReport.Due(period, FirstOfDecember, null));
        Assert.False(EarningsReport.Due(period, FirstOfDecember, "month:2026-11"));
        // 07:30 UTC is 08:30 in Warsaw
        Assert.False(EarningsReport.Due(period, new DateTime(2026, 12, 1, 7, 30, 0, DateTimeKind.Utc), null));
    }

    [Fact]
    public void Commission_is_what_refunds_left_without_cancelled_rows()
    {
        var totals = EarningsReport.Totals(
        [
            Row(1, 100m, 1.5m, 0m, PayoutStatus.Pending),
            Row(1, 20m, 0.3m, 0m, PayoutStatus.Pending),          // a second row of the same order
            Row(2, 64m, 0.96m, 0.48m, PayoutStatus.Processed),    // half refunded after it was paid out
            Row(3, 50m, 0.75m, 0m, PayoutStatus.Cancelled),       // fully refunded: not counted
        ]);
        Assert.Equal(2, totals.Orders);
        Assert.Equal(184m, totals.Sales);
        Assert.Equal(2.28m, totals.Commission);
        Assert.Equal(0.48m, totals.TakenBack);
        Assert.Equal(1.8m, totals.Waiting);
        Assert.Equal(0.48m, totals.PaidOut);
    }

    [Theory]
    [InlineData(0.96, 0.8, 20)]
    [InlineData(0.5, 1, -50)]
    [InlineData(1, 1, 0)]
    public void The_change_is_in_whole_percent(double now, double before, int expected) =>
        Assert.Equal(expected, EarningsReport.Change((decimal)now, (decimal)before));

    [Fact]
    public void No_change_line_without_a_period_before_and_money_in_pln()
    {
        Assert.Null(EarningsReport.Change(0.96m, 0m));
        Assert.Equal("0.96 PLN", EarningsReport.Money(0.96m));
        Assert.Equal("1,234.50 PLN", EarningsReport.Money(1234.5m));
    }

    private static DeveloperEarnings Row(int order, decimal gross, decimal commission, decimal reversed, PayoutStatus status) => new()
    {
        OrderId = order,
        GrossAmount = gross,
        DeveloperCommission = commission,
        ReversedCommission = reversed,
        PayoutStatus = status,
        EarnedAt = new DateTime(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc),
    };
}
