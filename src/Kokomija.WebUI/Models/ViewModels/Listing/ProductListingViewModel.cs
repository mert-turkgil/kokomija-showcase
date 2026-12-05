namespace Kokomija.Models.ViewModels.Listing
{
    /// <summary>
    /// The shopper's choices on a listing, bound from the query string (?size=3&amp;color=1&amp;pack=6&amp;min=10&amp;max=60&amp;sale=true&amp;sort=price_asc&amp;page=2).
    /// The same names the filter form posts, so every state is a shareable URL that works without JavaScript.
    /// </summary>
    public class ProductListingQuery
    {
        public List<int> Size { get; set; } = new();
        public List<int> Color { get; set; } = new();
        public List<int> Pack { get; set; } = new();
        public decimal? Min { get; set; }
        public decimal? Max { get; set; }

        /// <summary>"Tylko promocje": only what a running promotion makes cheaper.</summary>
        public bool Sale { get; set; }
        public string? Sort { get; set; }
        public int Page { get; set; } = 1;

        public bool HasFilters => Size.Count > 0 || Color.Count > 0 || Pack.Count > 0 || Min.HasValue || Max.HasValue || Sale;
    }

    /// <summary>Sale: the Promocje page (/pl/promocje, /en/sale), everything a running promotion makes cheaper.</summary>
    public enum ListingKind { All, Category, Search, Sale }

    public class ProductListingViewModel
    {
        public ListingKind Kind { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? SearchQuery { get; set; }
        public string? CategorySlug { get; set; }

        /// <summary>How many of the products here are on sale (the "Tylko promocje" choice shows only when there are some).</summary>
        public int SaleCount { get; set; }

        /// <summary>Only sale items are listed (the Promocje page, or "Tylko promocje"): "Największa obniżka" sorts them.</summary>
        public bool OnlySale => Kind == ListingKind.Sale || Query.Sale;

        /// <summary>The category is in the address (/pl/kategoria/{slug}), so links and the filter form don't repeat it.</summary>
        public bool CategoryInPath { get; set; }

        /// <summary>Shop › parent › category; the last one is the current page.</summary>
        public IReadOnlyList<ListingLink> Breadcrumbs { get; set; } = Array.Empty<ListingLink>();

        /// <summary>
        /// The row of categories under the title, "All" first: a category's subcategories (or its siblings, when it is a
        /// subcategory); on All products and on a category with no subcategories, every main category.
        /// </summary>
        public IReadOnlyList<ListingLink> Subcategories { get; set; } = Array.Empty<ListingLink>();

        /// <summary>The row holds the main categories, not one category's subcategories (its label for screen readers).</summary>
        public bool MainCategoryLinks { get; set; }

        public ProductListingQuery Query { get; set; } = new();
        public IReadOnlyList<ListingFacetOption> Sizes { get; set; } = Array.Empty<ListingFacetOption>();
        public IReadOnlyList<ListingFacetOption> Colors { get; set; } = Array.Empty<ListingFacetOption>();
        public IReadOnlyList<ListingFacetOption> Packs { get; set; } = Array.Empty<ListingFacetOption>();
        public decimal PriceFloor { get; set; }
        public decimal PriceCeiling { get; set; }

        /// <summary>Removable chips for the active filters.</summary>
        public IReadOnlyList<ListingChip> ActiveFilters { get; set; } = Array.Empty<ListingChip>();

        /// <summary>Products on this page (or pages 1..Page without JavaScript), in order.</summary>
        public IReadOnlyList<int> ProductIds { get; set; } = Array.Empty<int>();
        public int FirstIndex { get; set; }
        public int Total { get; set; }
        public int TotalInScope { get; set; }
        public int Shown { get; set; }
        public bool HasMore { get; set; }

        public IReadOnlyList<CouponCardViewModel> Coupons { get; set; } = Array.Empty<CouponCardViewModel>();

        /// <summary>
        /// This listing's address with the current filters, minus one (a chip's ✕), without any (clear), or at
        /// another page. The category or search term always stays.
        /// </summary>
        public string Url(string path, string? removeName = null, string? removeValue = null, int page = 1, bool clear = false)
        {
            var pairs = new List<KeyValuePair<string, string?>>();
            if (Kind == ListingKind.Category && !CategoryInPath) pairs.Add(new("slug", CategorySlug));
            if (Kind == ListingKind.Search) pairs.Add(new("q", SearchQuery));

            void Add(string name, IEnumerable<int> values)
            {
                foreach (var value in values)
                {
                    var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (!(removeName == name && removeValue == text))
                        pairs.Add(new(name, text));
                }
            }

            if (!clear)
            {
                Add("size", Query.Size);
                Add("color", Query.Color);
                Add("pack", Query.Pack);
                if (Query.Min.HasValue && removeName != "min") pairs.Add(new("min", Query.Min.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (Query.Max.HasValue && removeName != "max") pairs.Add(new("max", Query.Max.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (Query.Sale && removeName != "sale") pairs.Add(new("sale", "true"));
            }
            if (!string.IsNullOrEmpty(Query.Sort)) pairs.Add(new("sort", Query.Sort));
            if (page > 1) pairs.Add(new("page", page.ToString(System.Globalization.CultureInfo.InvariantCulture)));

            return path + Microsoft.AspNetCore.Http.QueryString.Create(pairs);
        }

        /// <summary>Polish plural forms: 1 produkt, 2–4 produkty, 5+ produktów (12–14 too).</summary>
        public static string CountKey(int n)
        {
            if (n == 1) return "Listing_CountOne";
            var tens = n % 100;
            return n % 10 is >= 2 and <= 4 && tens is < 12 or > 14 ? "Listing_CountFew" : "Listing_Count";
        }
    }

    public record ListingLink(string Name, string Url, bool Current = false, string? PhotoUrl = null);

    public class ListingFacetOption
    {
        public int Value { get; set; }
        public string Label { get; set; } = string.Empty;
        public int Count { get; set; }
        public bool Selected { get; set; }
        public string? Hex { get; set; }
        public bool IsLight { get; set; }
    }

    public record ListingChip(string Label, string Name, string Value);
}
