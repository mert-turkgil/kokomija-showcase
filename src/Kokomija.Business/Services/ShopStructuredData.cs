using System.Globalization;

namespace Kokomija.Services
{
    /// <summary>A product page as Google's structured data needs it; every URL absolute, every text plain.</summary>
    public record ProductLdInput(
        string Name,
        string Description,
        string Url,
        string GroupId,
        string? Category,
        IReadOnlyList<ProductLdImage> Images,
        IReadOnlyList<ProductLdVariant> Variants,
        IReadOnlyList<ProductLdReview> Reviews,
        IReadOnlyList<ShippingRateFact> Rates,
        string? PackGtin,
        IReadOnlyList<decimal>? Ratings = null,    // every published rating, when Reviews holds only the newest ones
        ProductLdSale? Sale = null);

    /// <summary>A running promotion: each variant's price less <see cref="Percent"/>, until <see cref="EndsAt"/>; the struck price is the
    /// lowest of the 30 days before it, given only when the sale is really below it.</summary>
    public record ProductLdSale(int Percent, DateTime EndsAt, decimal? StruckPrice);

    public record ProductLdImage(string Url, int? ColorId);

    /// <summary>One buyable size × colour: its own SKU, barcode, regular price (what checkout charges) and stock.</summary>
    public record ProductLdVariant(string? Sku, string? Gtin, int? SizeId, string? Size, int? ColorId, string? Color, decimal Price, int Stock);

    /// <summary>A published review. <see cref="Author"/> null when the reviewer has no first name: such a review counts in the
    /// rating but is not quoted.</summary>
    public record ProductLdReview(string? Author, decimal Rating, DateTime CreatedAt, string Text);

    /// <summary>
    /// Google's structured data for the shop (schema.org JSON-LD), built from real data only:
    /// <list type="bullet">
    /// <item>a product page is a <c>ProductGroup</c> whose variants (size × colour) each carry their own offer, or a plain
    /// <c>Product</c> when there is one variant; the price is what everyone pays, never a coupon price: the regular price, or a
    /// running promotion's with its last day and the lowest earlier price as Google's strikethrough price;</item>
    /// <item>a rating only from published reviews; a barcode only when its check digit is right, under the key its length
    /// calls for; photos only when there are real ones;</item>
    /// <item>shipping (each rate, free from its threshold, 1–2 days to dispatch) and the 14-day return policy, shop-wide on the
    /// Organization, and the Polish delivery on each offer.</item>
    /// </list>
    /// Checked against Google's documentation (product variants, merchant listings, return and shipping policies) 2026-11-17.
    /// Serialised by the web layer (JsonLd.Script).
    /// </summary>
    public static class ShopStructuredData
    {
        private const string Schema = "https://schema.org/";
        private const string Currency = "PLN";
        private const string Brand = "Kokomija";
        private const int QuotedReviews = 5;

        // ---------- Product page ----------

        public static Dictionary<string, object?> Product(ProductLdInput p)
        {
            var images = p.Images.Select(i => i.Url).Distinct().ToArray();
            var variants = p.Variants.Where(v => v.Price > 0).ToList();
            var sizes = variants.Select(v => v.SizeId).Where(id => id.HasValue).Distinct().Count();
            var colours = variants.Select(v => v.ColorId).Where(id => id.HasValue).Distinct().Count();

            var ld = new Dictionary<string, object?>
            {
                ["@context"] = "https://schema.org",
                ["@type"] = "Product",   // ProductGroup below when sizes or colours vary
                ["name"] = p.Name,
                ["description"] = Plain(p.Description),
                ["url"] = p.Url,
                ["image"] = images.Length > 0 ? images : null,
                ["brand"] = new Dictionary<string, object?> { ["@type"] = "Brand", ["name"] = Brand },
                ["category"] = string.IsNullOrWhiteSpace(p.Category) ? null : p.Category
            };
            AddReviews(ld, p.Reviews, p.Ratings);

            if (variants.Count <= 1 || (sizes <= 1 && colours <= 1))
            {
                // One thing to buy: a plain product with one offer (the one in stock, if any)
                var only = variants.OrderByDescending(v => v.Stock > 0).FirstOrDefault();
                ld["@type"] = "Product";
                ld["sku"] = Text(only?.Sku);
                AddGtin(ld, only?.Gtin, p.PackGtin);
                ld["size"] = only?.Size;
                ld["color"] = only?.Color;
                ld["offers"] = only == null ? null : Offer(only, p.Url, p.Rates, p.Sale);
                return ld;
            }

            ld["@type"] = "ProductGroup";
            ld["productGroupID"] = p.GroupId;
            var variesBy = new List<string>();
            if (sizes > 1) variesBy.Add(Schema + "size");
            if (colours > 1) variesBy.Add(Schema + "color");
            ld["variesBy"] = variesBy.Count > 0 ? variesBy : null;
            ld["hasVariant"] = variants.Select(v =>
            {
                var url = VariantUrl(p.Url, v);
                var variant = new Dictionary<string, object?>
                {
                    ["@type"] = "Product",
                    ["name"] = VariantName(p.Name, v),
                    ["sku"] = Text(v.Sku),
                    ["size"] = v.Size,
                    ["color"] = v.Color,
                    ["image"] = p.Images.FirstOrDefault(i => v.ColorId.HasValue && i.ColorId == v.ColorId)?.Url ?? images.FirstOrDefault(),
                    ["offers"] = Offer(v, url, p.Rates, p.Sale)
                };
                AddGtin(variant, v.Gtin, p.PackGtin);
                return variant;
            }).ToArray();
            return ld;
        }

        /// <summary>The page's own address with the variant chosen; the product page preselects it (product-page.js).</summary>
        public static string VariantUrl(string url, ProductLdVariant v)
        {
            var query = new List<string>();
            if (v.SizeId.HasValue) query.Add("size=" + v.SizeId.Value.ToString(CultureInfo.InvariantCulture));
            if (v.ColorId.HasValue) query.Add("color=" + v.ColorId.Value.ToString(CultureInfo.InvariantCulture));
            return query.Count == 0 ? url : url + (url.Contains('?') ? "&" : "?") + string.Join("&", query);
        }

        private static string VariantName(string name, ProductLdVariant v)
        {
            var parts = new[] { v.Size, v.Color }.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
            return parts.Length == 0 ? name : $"{name} ({string.Join(", ", parts)})";
        }

        private static Dictionary<string, object?> Offer(ProductLdVariant v, string url, IReadOnlyList<ShippingRateFact> rates, ProductLdSale? sale)
        {
            var price = sale == null ? v.Price : PromotionRules.Apply(v.Price, sale.Percent);
            var offer = new Dictionary<string, object?>
            {
                ["@type"] = "Offer",
                ["url"] = url,
                ["price"] = Money(price),
                ["priceCurrency"] = Currency,
                ["availability"] = Schema + (v.Stock > 0 ? "InStock" : "OutOfStock"),
                ["itemCondition"] = Schema + "NewCondition"
            };
            if (sale != null)
            {
                // The sale's last day, and the price it is measured from (Google: the active price stays on the offer, the struck one
                // is a UnitPriceSpecification of priceType StrikethroughPrice; checked 2026-12-02)
                offer["priceValidUntil"] = PromotionRules.LastDay(sale.EndsAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (sale.StruckPrice is decimal struck && struck > price)
                    offer["priceSpecification"] = new Dictionary<string, object?>
                    {
                        ["@type"] = "UnitPriceSpecification",
                        ["priceType"] = Schema + "StrikethroughPrice",
                        ["price"] = Money(struck),
                        ["priceCurrency"] = Currency
                    };
            }

            // Delivery in Poland for this item on its own: the cheapest rate, free from that rate's threshold. The other
            // countries, and the threshold itself, are on the Organization (ShippingService).
            var home = rates
                .Where(r => r.Countries.Contains("PL"))
                .Select(r => (Rate: r, Cost: r.CostFor(price)))
                .OrderBy(x => x.Cost).ThenBy(x => x.Rate.MaxDays)
                .FirstOrDefault();
            if (home.Rate != null)
            {
                offer["shippingDetails"] = new Dictionary<string, object?>
                {
                    ["@type"] = "OfferShippingDetails",
                    ["shippingRate"] = Amount(home.Cost),
                    ["shippingDestination"] = Destination("PL"),
                    ["deliveryTime"] = new Dictionary<string, object?>
                    {
                        ["@type"] = "ShippingDeliveryTime",
                        ["handlingTime"] = Days(ShippingFacts.HandlingDaysMin, ShippingFacts.HandlingDaysMax),
                        ["transitTime"] = Days(home.Rate.MinDays, home.Rate.MaxDays)
                    }
                };
            }
            return offer;
        }

        private static void AddReviews(Dictionary<string, object?> ld, IReadOnlyList<ProductLdReview> reviews,
            IReadOnlyList<decimal>? allRatings)
        {
            var rated = reviews.Where(r => r.Rating > 0).ToList();
            var ratings = (allRatings ?? reviews.Select(r => r.Rating).ToList()).Where(r => r > 0).ToList();
            if (ratings.Count == 0)
                return;   // no rating at all rather than a rating of nothing

            ld["aggregateRating"] = new Dictionary<string, object?>
            {
                ["@type"] = "AggregateRating",
                ["ratingValue"] = Math.Round(ratings.Average(r => Stars(r)), 1, MidpointRounding.AwayFromZero),
                ["reviewCount"] = ratings.Count,
                ["bestRating"] = 5,
                ["worstRating"] = 1
            };

            var quoted = rated
                .Where(r => !string.IsNullOrWhiteSpace(r.Author) && !string.IsNullOrWhiteSpace(r.Text))
                .OrderByDescending(r => r.CreatedAt)
                .Take(QuotedReviews)
                .Select(r => new Dictionary<string, object?>
                {
                    ["@type"] = "Review",
                    ["author"] = new Dictionary<string, object?> { ["@type"] = "Person", ["name"] = r.Author!.Trim() },
                    ["datePublished"] = r.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["reviewBody"] = r.Text.Trim(),
                    ["reviewRating"] = new Dictionary<string, object?>
                    {
                        ["@type"] = "Rating",
                        ["ratingValue"] = Stars(r.Rating),
                        ["bestRating"] = 5,
                        ["worstRating"] = 1
                    }
                })
                .ToArray();
            if (quoted.Length > 0)
                ld["review"] = quoted;
        }

        /// <summary>A review's stars as the page shows them: 1–5, halves rounded up.</summary>
        public static int Stars(decimal rating) => (int)Math.Clamp(Math.Round(rating, MidpointRounding.AwayFromZero), 1, 5);

        /// <summary>A barcode under the key its length calls for (gtin8/12/13/14), and only with a right check digit. A size ×
        /// colour's own code comes first, then the pack's.</summary>
        public static void AddGtin(Dictionary<string, object?> ld, string? own, string? pack)
        {
            var code = new[] { own, pack }.Select(Gtin.Clean).FirstOrDefault(Gtin.IsValid);
            if (code != null)
                ld["gtin" + code.Length.ToString(CultureInfo.InvariantCulture)] = code;
        }

        // ---------- The shop (Organization, home page) ----------

        /// <summary>The 14-day return (ReturnWindow), by post, return postage paid by the customer unless the item is faulty
        /// or wrong (FAQ "Kto płaci za odesłanie paczki?"). Sent back to Poland.</summary>
        public static Dictionary<string, object?> ReturnPolicy() => new()
        {
            ["@type"] = "MerchantReturnPolicy",
            ["applicableCountry"] = ShippingFacts.Countries.ToArray(),
            ["returnPolicyCountry"] = "PL",
            ["returnPolicyCategory"] = Schema + "MerchantReturnFiniteReturnWindow",
            ["merchantReturnDays"] = ReturnWindow.Days,
            ["returnMethod"] = Schema + "ReturnByMail",
            ["returnFees"] = Schema + "ReturnFeesCustomerResponsibility",
            ["refundType"] = Schema + "FullRefund",
            ["itemDefectReturnFees"] = Schema + "FreeReturn"
        };

        /// <summary>Every active rate to every country it reaches: its price below the free threshold, nothing from it.</summary>
        public static Dictionary<string, object?>? ShippingService(IReadOnlyList<ShippingRateFact> rates)
        {
            var conditions = new List<Dictionary<string, object?>>();
            foreach (var rate in rates)
            {
                foreach (var country in rate.Countries)
                {
                    var transit = new Dictionary<string, object?> { ["@type"] = "ServicePeriod", ["duration"] = Days(rate.MinDays, rate.MaxDays) };
                    if (rate.FreeFrom is { } free && free > 0 && rate.Price > 0)
                    {
                        conditions.Add(Condition(country, Amount(rate.Price), transit, new Dictionary<string, object?>
                        {
                            ["@type"] = "MonetaryAmount", ["maxValue"] = Money(free - 0.01m), ["currency"] = Currency
                        }));
                        conditions.Add(Condition(country, Amount(0), transit, new Dictionary<string, object?>
                        {
                            ["@type"] = "MonetaryAmount", ["minValue"] = Money(free), ["currency"] = Currency
                        }));
                    }
                    else
                    {
                        conditions.Add(Condition(country, Amount(rate.FreeFrom is 0 ? 0 : rate.Price), transit, null));
                    }
                }
            }
            if (conditions.Count == 0)
                return null;

            return new Dictionary<string, object?>
            {
                ["@type"] = "ShippingService",
                ["name"] = "Kokomija",
                ["handlingTime"] = new Dictionary<string, object?>
                {
                    ["@type"] = "ServicePeriod",
                    ["duration"] = Days(ShippingFacts.HandlingDaysMin, ShippingFacts.HandlingDaysMax),
                    ["businessDays"] = new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday" }
                },
                ["shippingConditions"] = conditions.ToArray()
            };

            static Dictionary<string, object?> Condition(string country, object rate, object transit, object? orderValue) => new()
            {
                ["@type"] = "ShippingConditions",
                ["shippingDestination"] = Destination(country),
                ["orderValue"] = orderValue,
                ["shippingRate"] = rate,
                ["transitTime"] = transit
            };
        }

        /// <summary>The shop: only what the owner filled in (Admin → Dane firmy), plus the return and shipping rules.</summary>
        public static Dictionary<string, object?> Organization(string origin, CompanyProfile company, IReadOnlyList<ShippingRateFact> rates) => new()
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "OnlineStore",
            ["name"] = Brand,
            ["legalName"] = Text(company.LegalName),
            ["url"] = origin + "/",
            ["logo"] = origin + "/img/brand/icon-512.png",
            ["telephone"] = Text(company.Phone),
            ["taxID"] = Text(company.Nip),
            ["hasMerchantReturnPolicy"] = ReturnPolicy(),
            ["hasShippingService"] = ShippingService(rates)
        };

        // ---------- Writing it ----------

        /// <summary>
        /// The JSON for a page: every empty field left out, at any depth (System.Text.Json's "ignore nulls" skips class
        /// properties only, not dictionary entries, so a null used to reach Google as <c>"image": null</c>). The default
        /// encoder escapes &lt;, &gt; and &amp;, so shop text can't close the script element.
        /// </summary>
        public static string ToJson(object data)
        {
            var node = System.Text.Json.JsonSerializer.SerializeToNode(data);
            Prune(node);
            return node?.ToJsonString() ?? "{}";

            static void Prune(System.Text.Json.Nodes.JsonNode? node)
            {
                switch (node)
                {
                    case System.Text.Json.Nodes.JsonObject obj:
                        foreach (var key in obj.Where(p => p.Value is null).Select(p => p.Key).ToList())
                            obj.Remove(key);
                        foreach (var property in obj)
                            Prune(property.Value);
                        break;
                    case System.Text.Json.Nodes.JsonArray list:
                        for (var i = list.Count - 1; i >= 0; i--)
                        {
                            if (list[i] is null) list.RemoveAt(i);
                            else Prune(list[i]);
                        }
                        break;
                }
            }
        }

        // ---------- Pieces ----------

        private static Dictionary<string, object?> Destination(string country) => new() { ["@type"] = "DefinedRegion", ["addressCountry"] = country };

        private static Dictionary<string, object?> Amount(decimal value) => new() { ["@type"] = "MonetaryAmount", ["value"] = Money(value), ["currency"] = Currency };

        private static Dictionary<string, object?> Days(int min, int max) => new()
        {
            ["@type"] = "QuantitativeValue",
            ["minValue"] = Math.Max(0, min),
            ["maxValue"] = Math.Max(Math.Max(0, min), max),
            ["unitCode"] = "DAY"
        };

        /// <summary>A price as a number with two decimals at most (29.85, not "29,85").</summary>
        private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

        private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        /// <summary>Plain text for a description: tags out, spaces folded, at most 5,000 characters.</summary>
        public static string Plain(string? html)
        {
            if (string.IsNullOrWhiteSpace(html))
                return string.Empty;
            // A block ends a word (a paragraph, a line break, a list item); an inline tag (<b>, <a>) is only dropped
            var text = System.Text.RegularExpressions.Regex.Replace(html,
                @"<(?:br|/?(?:p|div|li|ul|ol|h[1-6]|tr|td|th|table|section|blockquote))\b[^>]*>", " ",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", string.Empty);
            text = System.Net.WebUtility.HtmlDecode(text);
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
            return text.Length > 5000 ? text[..4999].TrimEnd() + "…" : text;
        }
    }
}
