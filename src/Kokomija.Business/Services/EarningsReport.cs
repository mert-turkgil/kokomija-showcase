using System.Globalization;
using Kokomija.Entity;

namespace Kokomija.Services
{
    public enum ReportCadence { Daily, Weekly, Monthly }

    /// <summary>
    /// One finished stretch of time a report covers, in Polish time: yesterday, last Monday to Sunday, or last calendar month.
    /// <see cref="Key"/> names it ("day:2026-11-30", "week:2026-11-23", "month:2026-11"), so a report goes once per period.
    /// </summary>
    public sealed record ReportPeriod(ReportCadence Cadence, DateTime StartUtc, DateTime EndUtc, DateTime FirstDay, string Key);

    /// <summary>What a period earned the developer, from its <see cref="DeveloperEarnings"/> rows.</summary>
    public sealed record EarningsTotals(int Orders, decimal Sales, decimal Commission, decimal TakenBack, decimal Waiting, decimal PaidOut);

    /// <summary>
    /// The developer's earnings reports (EarningsReportWorker): which period is due, and what it earned. Commission is counted the
    /// way the developer page counts it: what was earned minus what refunds took back, without cancelled rows. Money is PLN.
    /// </summary>
    public static class EarningsReport
    {
        /// <summary>Reports go out from this hour of the Polish morning.</summary>
        public const int SendFromHour = 9;

        /// <summary>The last finished period of a kind, seen at <paramref name="nowUtc"/>.</summary>
        public static ReportPeriod Previous(ReportCadence cadence, DateTime nowUtc)
        {
            var today = ShopClock.Now(nowUtc).Date;
            var (first, next) = cadence switch
            {
                ReportCadence.Daily => (today.AddDays(-1), today),
                ReportCadence.Weekly => WeekBefore(today),
                _ => (new DateTime(today.Year, today.Month, 1).AddMonths(-1), new DateTime(today.Year, today.Month, 1)),
            };
            var key = cadence switch
            {
                ReportCadence.Daily => "day:" + first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ReportCadence.Weekly => "week:" + first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => "month:" + first.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            };
            return new ReportPeriod(cadence, Utc(first), Utc(next), first, key);
        }

        /// <summary>The period before this one, for the comparison line.</summary>
        public static ReportPeriod Before(ReportPeriod period) =>
            Previous(period.Cadence, period.StartUtc.AddMinutes(1));

        /// <summary>Whether a report is due: past nine in the Polish morning, and its period not yet reported.</summary>
        public static bool Due(ReportPeriod period, DateTime nowUtc, string? lastSentKey) =>
            ShopClock.Now(nowUtc).Hour >= SendFromHour && period.Key != lastSentKey;

        public static EarningsTotals Totals(IEnumerable<DeveloperEarnings> rows)
        {
            var counted = rows.Where(r => r.PayoutStatus != PayoutStatus.Cancelled).ToList();
            static decimal Net(DeveloperEarnings r) => r.DeveloperCommission - r.ReversedCommission;
            return new EarningsTotals(
                counted.Select(r => r.OrderId).Distinct().Count(),
                counted.Sum(r => r.GrossAmount),
                counted.Sum(Net),
                counted.Sum(r => r.ReversedCommission),
                counted.Where(r => r.PayoutStatus == PayoutStatus.Pending).Sum(Net),
                counted.Where(r => r.PayoutStatus == PayoutStatus.Processed).Sum(Net));
        }

        /// <summary>The change against the period before, in whole percent; null when the period before earned nothing.</summary>
        public static int? Change(decimal now, decimal before) =>
            before > 0 ? (int)Math.Round((now - before) / before * 100m, MidpointRounding.AwayFromZero) : null;

        /// <summary>"0.96 PLN": the developer's e-mails are in English, the money is the shop's.</summary>
        public static string Money(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture) + " PLN";

        /// <summary>How the period is named: "30 November 2026", "23–29 November 2026", "November 2026".</summary>
        public static string Name(ReportPeriod period)
        {
            var english = CultureInfo.GetCultureInfo("en-GB");
            var last = period.Cadence switch
            {
                ReportCadence.Weekly => period.FirstDay.AddDays(6),
                _ => period.FirstDay,
            };
            return period.Cadence switch
            {
                ReportCadence.Daily => period.FirstDay.ToString("d MMMM yyyy", english),
                ReportCadence.Weekly when period.FirstDay.Month == last.Month =>
                    $"{period.FirstDay.Day}–{last.ToString("d MMMM yyyy", english)}",
                ReportCadence.Weekly => $"{period.FirstDay.ToString("d MMMM", english)} – {last.ToString("d MMMM yyyy", english)}",
                _ => period.FirstDay.ToString("MMMM yyyy", english),
            };
        }

        // Last week: the Monday before this week's Monday, to this week's Monday
        private static (DateTime First, DateTime Next) WeekBefore(DateTime today)
        {
            var sinceMonday = ((int)today.DayOfWeek + 6) % 7;
            var thisMonday = today.AddDays(-sinceMonday);
            return (thisMonday.AddDays(-7), thisMonday);
        }

        private static DateTime Utc(DateTime shopMidnight) =>
            TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(shopMidnight, DateTimeKind.Unspecified), ShopClock.Zone);
    }
}
