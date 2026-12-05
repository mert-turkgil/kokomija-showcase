namespace Kokomija.Services
{
    /// <summary>
    /// The shop's own day: Kokomija works in Polish time (Europe/Warsaw, with summer time), while the database stores
    /// UTC. "Today" on the admin dashboard starts at midnight in Poland, not at midnight UTC.
    /// </summary>
    public static class ShopClock
    {
        public static readonly TimeZoneInfo Zone = FindZone();

        /// <summary>Converts a stored UTC time to shop time (an unspecified kind is read as UTC).</summary>
        public static DateTime ToShopTime(DateTime utc) =>
            TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

        /// <summary>The current time in Poland.</summary>
        public static DateTime Now(DateTime? utcNow = null) => ToShopTime(utcNow ?? DateTime.UtcNow);

        /// <summary>Midnight of the shop's current day, as a UTC instant for database queries.</summary>
        public static DateTime TodayStartUtc(DateTime? utcNow = null) =>
            TimeZoneInfo.ConvertTimeToUtc(Now(utcNow).Date, Zone);

        /// <summary>Midnight of the 1st of the shop's current month, as a UTC instant.</summary>
        public static DateTime MonthStartUtc(DateTime? utcNow = null)
        {
            var now = Now(utcNow);
            return TimeZoneInfo.ConvertTimeToUtc(new DateTime(now.Year, now.Month, 1), Zone);
        }

        // IANA id first (Linux and .NET's ICU on Windows), the Windows id as a fallback
        private static TimeZoneInfo FindZone()
        {
            foreach (var id in new[] { "Europe/Warsaw", "Central European Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (TimeZoneNotFoundException) { }
                catch (InvalidTimeZoneException) { }
            }
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>
    /// Plural forms for counted text: Polish has three ("1 zamówienie", "2 zamówienia", "5 zamówień"), English two.
    /// Resx keys end in the form's name: <c>Key_One</c>, <c>Key_Few</c>, <c>Key_Many</c>.
    /// </summary>
    public static class Plurals
    {
        public static string Form(long count, string language)
        {
            var n = Math.Abs(count);
            if (!language.StartsWith("pl", StringComparison.OrdinalIgnoreCase))
                return n == 1 ? "One" : "Many";

            if (n == 1) return "One";
            var lastDigit = n % 10;
            var lastTwo = n % 100;
            return lastDigit is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? "Few" : "Many";
        }

        public static string Key(string baseKey, long count, string language) => $"{baseKey}_{Form(count, language)}";
    }
}
