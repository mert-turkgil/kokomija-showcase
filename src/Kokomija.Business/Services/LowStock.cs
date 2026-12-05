using System.Globalization;

namespace Kokomija.Services
{
    /// <summary>Where a stock change came from (StockChange.Source).</summary>
    public static class StockSources
    {
        public const string Order = "order";
        public const string Cancel = "cancel";
        public const string Return = "return";
        public const string Panel = "panel";
        public const string System = "system";
    }

    /// <summary>A product that is out or running low: its total pieces across its sizes and colours.</summary>
    public sealed record LowStockItem(int ProductId, string Name, int Stock);

    /// <summary>
    /// When the shop is told by e-mail that stock runs low: only when something new is on the list since the last e-mail, so the
    /// same list doesn't arrive every day. A product that recovers and runs low again is new again.
    /// </summary>
    public static class LowStockRules
    {
        public static bool Warn(IEnumerable<int> current, IEnumerable<int> told) => current.Except(told).Any();

        public static IReadOnlySet<int> Parse(string? stored) =>
            (stored ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(id => int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
                .Where(n => n > 0)
                .ToHashSet();

        public static string Format(IEnumerable<int> ids) =>
            string.Join(",", ids.Distinct().Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }
}
