namespace Kokomija.Services
{
    /// <summary>
    /// The record of who did what in the panel (StaffAction): how long it is kept, how much a page shows, and the wording key of
    /// each action (resx <c>Activity_{Area}_{Action}</c>, e.g. <c>Activity_AdminOrders_Ship</c>).
    /// </summary>
    public static class StaffActionRules
    {
        /// <summary>A year: long enough to answer "who sent this, who refunded that" about any order still in its warranty talk.</summary>
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(365);

        /// <summary>Rows on one page of the team's history.</summary>
        public const int PageSize = 50;

        /// <summary>Rows on an order's page.</summary>
        public const int OnOrder = 20;

        /// <summary>The words of one action, from its page and button.</summary>
        public static string Key(string area, string action) => $"Activity_{area}_{action}";

        /// <summary>The id an action was done on, from its arguments: the first of id, orderId, productId, ticketId that has one.</summary>
        public static string? Target(IEnumerable<KeyValuePair<string, object?>> given)
        {
            var arguments = given.ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var name in new[] { "id", "orderId", "productId", "ticketId" })
            {
                if (arguments.TryGetValue(name, out var value) && value is not null)
                {
                    var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(text) && text != "0") return text.Length > 64 ? text[..64] : text;
                }
            }
            return null;
        }
    }
}
