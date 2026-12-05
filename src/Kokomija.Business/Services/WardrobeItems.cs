using System.Text.Json;

namespace Kokomija.Services
{
    /// <summary>One thing hanging in a home page wardrobe: what it is (a 3D object of js/fabric-rail.js) and its colour.</summary>
    public sealed record WardrobeItem(string Kind, string Colour);

    /// <summary>
    /// What hangs in each of the two home page wardrobes (Admin → Szafy na stronie głównej), before the framed photo if there is
    /// one: at least one 3D object, at most three. Staff choose from the objects the rail can draw and from the shop's own
    /// colours; a new object is the developer's to add (a request from the same page). Stored as JSON in SiteSettings
    /// (HomeDoorsService); anything unreadable or unknown falls back to the default, so the home page never breaks.
    /// </summary>
    public static class WardrobeItems
    {
        public const int Min = 1;
        public const int Max = 3;

        /// <summary>
        /// The objects js/fabric-rail.js draws (its GARMENTS), in the order the panel offers them. A new one needs its outline
        /// there, its name here, resx Wardrobe_Kind_{kind}, and tools/wardrobe/shapes.mjs run again for the panel's silhouettes.
        /// </summary>
        public static readonly IReadOnlyList<string> Kinds = ["briefs", "socks", "bra", "towel", "tee", "hoodie"];

        /// <summary>The colours on offer and the design token each one is drawn with (the same as the rest of the shop).</summary>
        public static readonly IReadOnlyDictionary<string, string> Colours = new Dictionary<string, string>
        {
            ["terracotta"] = "--kk-terracotta-500",
            ["linen"] = "--kk-linen",
            ["amber"] = "--kk-amber-400",
            ["sage"] = "--kk-sage-500",
            ["navy"] = "--kk-navy-500",
        };

        /// <summary>The owner's choice for a wardrobe nobody has set: one pair of briefs, a different colour in each.</summary>
        public static IReadOnlyList<WardrobeItem> Default(int door) =>
            [new("briefs", door % 2 == 0 ? "terracotta" : "linen")];

        public static bool IsKind(string? kind) => kind != null && Kinds.Contains(kind);
        public static bool IsColour(string? colour) => colour != null && Colours.ContainsKey(colour);

        /// <summary>
        /// The valid items of a list, in order, at most <see cref="Max"/>; null when none is valid. An unknown object or colour is
        /// dropped rather than guessed.
        /// </summary>
        public static IReadOnlyList<WardrobeItem>? Clean(IEnumerable<WardrobeItem?> items)
        {
            var valid = items
                .Where(i => i != null && IsKind(i.Kind) && IsColour(i.Colour))
                .Select(i => i!)
                .Take(Max)
                .ToList();
            return valid.Count >= Min ? valid : null;
        }

        /// <summary>A stored list, or the default when it is missing or can't be read.</summary>
        public static IReadOnlyList<WardrobeItem> Parse(string? json, int door)
        {
            if (string.IsNullOrWhiteSpace(json))
                return Default(door);
            try
            {
                var stored = JsonSerializer.Deserialize<List<WardrobeItem?>>(json, Json);
                return stored == null ? Default(door) : Clean(stored) ?? Default(door);
            }
            catch (JsonException)
            {
                return Default(door);
            }
        }

        public static string Serialize(IEnumerable<WardrobeItem> items) => JsonSerializer.Serialize(items, Json);

        /// <summary>What the home page hands the 3D scene: [[kind, colour token], …].</summary>
        public static string ForScene(IEnumerable<WardrobeItem> items) =>
            JsonSerializer.Serialize(items.Select(i => new[] { i.Kind, Colours[i.Colour] }));

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    }
}
