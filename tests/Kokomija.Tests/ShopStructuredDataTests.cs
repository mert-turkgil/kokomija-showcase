using System.Text.Json;
using System.Text.Json.Nodes;
using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// Google's structured data (ShopStructuredData): only real data, in the shape Google's documentation asks for. The
/// Search Console errors of 2026-10 (a rating of 0 from 0 reviews, an AggregateOffer without offerCount) must not come back.
/// </summary>
public class ShopStructuredDataTests
{
    private const string Url = "https://kokomija.com/pl/produkt/majtki-3-pak";

    private static readonly ShippingRateFact Paczkomat = new("InPost Paczkomat", "PL", 9.99m, 100m, 1, 2);
    private static readonly ShippingRateFact Dhl = new("DHL Standard", null, 29.99m, null, 3, 5);

    private static ProductLdVariant Variant(int size, string sizeName, int colour, string colourName, int stock = 5, string? gtin = null, decimal price = 29.85m) =>
        new($"KK-{size}-{colour}", gtin, size, sizeName, colour, colourName, price, stock);

    private static ProductLdInput Input(IReadOnlyList<ProductLdVariant> variants, IReadOnlyList<ProductLdReview>? reviews = null,
        IReadOnlyList<ProductLdImage>? images = null, string? packGtin = null) => new(
        "Majtki damskie 3-pak", "<p>Bawełniane, <b>miękkie</b>.</p>", Url, "42", "Damskie",
        images ?? new[] { new ProductLdImage("https://kokomija.com/img/p/1.jpg", null), new ProductLdImage("https://kokomija.com/img/p/2.jpg", 7) },
        variants, reviews ?? Array.Empty<ProductLdReview>(), new[] { Paczkomat, Dhl }, packGtin);

    // Exactly what the page writes (JsonLd.Script)
    private static JsonObject Json(object data) => JsonNode.Parse(ShopStructuredData.ToJson(data))!.AsObject();

    [Fact]
    public void No_reviews_means_no_rating_at_all()
    {
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") })));
        Assert.False(ld.ContainsKey("aggregateRating"));
        Assert.False(ld.ContainsKey("review"));
    }

    [Fact]
    public void A_rating_counts_real_reviews_between_one_and_five()
    {
        var reviews = new[]
        {
            new ProductLdReview("Anna", 5m, new DateTime(2026, 11, 1), "Świetne."),
            new ProductLdReview(null, 4.5m, new DateTime(2026, 11, 2), "Dobre."),
            new ProductLdReview("Ola", 3m, new DateTime(2026, 11, 3), "")
        };
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") }, reviews)));

        var rating = ld["aggregateRating"]!.AsObject();
        Assert.Equal(3, rating["reviewCount"]!.GetValue<int>());
        var value = rating["ratingValue"]!.GetValue<decimal>();
        Assert.InRange(value, 1m, 5m);
        Assert.Equal(4.3m, value);   // 5, 5 (4.5 rounds up), 3

        // Only reviews with a name and words are quoted
        var quoted = ld["review"]!.AsArray();
        Assert.Single(quoted);
        Assert.Equal("Anna", quoted[0]!["author"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void A_half_star_rounds_up_as_the_page_shows_it()
    {
        Assert.Equal(5, ShopStructuredData.Stars(4.5m));
        Assert.Equal(3, ShopStructuredData.Stars(2.5m));
        Assert.Equal(1, ShopStructuredData.Stars(0.5m));
    }

    [Fact]
    public void One_variant_is_a_plain_product_with_one_offer()
    {
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") })));
        Assert.Equal("Product", ld["@type"]!.GetValue<string>());
        var offer = ld["offers"]!.AsObject();
        Assert.Equal("Offer", offer["@type"]!.GetValue<string>());
        Assert.False(offer.ContainsKey("offerCount"));
        Assert.Equal(29.85m, offer["price"]!.GetValue<decimal>());
        Assert.Equal("PLN", offer["priceCurrency"]!.GetValue<string>());
        Assert.Equal(Url, offer["url"]!.GetValue<string>());
    }

    [Fact]
    public void Sizes_and_colours_make_a_product_group_with_one_offer_each()
    {
        var variants = new[]
        {
            Variant(1, "S", 7, "Czarny", stock: 3),
            Variant(2, "M", 7, "Czarny", stock: 0),
            Variant(1, "S", 8, "Biały", stock: 1)
        };
        var ld = Json(ShopStructuredData.Product(Input(variants)));

        Assert.Equal("ProductGroup", ld["@type"]!.GetValue<string>());
        Assert.Equal("42", ld["productGroupID"]!.GetValue<string>());
        var varies = ld["variesBy"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Equal(new[] { "https://schema.org/size", "https://schema.org/color" }, varies);

        var each = ld["hasVariant"]!.AsArray();
        Assert.Equal(3, each.Count);
        Assert.Equal("https://schema.org/InStock", each[0]!["offers"]!["availability"]!.GetValue<string>());
        Assert.Equal("https://schema.org/OutOfStock", each[1]!["offers"]!["availability"]!.GetValue<string>());
        Assert.Equal(Url + "?size=2&color=7", each[1]!["offers"]!["url"]!.GetValue<string>());
        Assert.Equal("M", each[1]!["size"]!.GetValue<string>());
        Assert.Equal("Czarny", each[1]!["color"]!.GetValue<string>());
        // The colour's own photo when there is one
        Assert.Equal("https://kokomija.com/img/p/2.jpg", each[0]!["image"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("5901234123457", "gtin13")]   // valid EAN-13
    [InlineData("96385074", "gtin8")]          // valid EAN-8
    [InlineData("036000291452", "gtin12")]     // valid UPC-A
    public void A_barcode_goes_under_the_key_its_length_calls_for(string code, string key)
    {
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny", gtin: code) })));
        Assert.Equal(code, ld[key]!.GetValue<string>());
    }

    [Fact]
    public void A_made_up_barcode_is_left_out_and_the_packs_code_fills_in()
    {
        // The seeded pack codes have wrong check digits: none of them may reach Google
        var wrong = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny", gtin: "5901234100011") })));
        Assert.DoesNotContain(wrong, p => p.Key.StartsWith("gtin"));

        var pack = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") }, packGtin: "5901234123457")));
        Assert.Equal("5901234123457", pack["gtin13"]!.GetValue<string>());
    }

    [Fact]
    public void Delivery_in_poland_is_the_cheapest_rate_and_free_from_its_threshold()
    {
        var cheap = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny", price: 29.85m) })));
        var shipping = cheap["offers"]!["shippingDetails"]!;
        Assert.Equal(9.99m, shipping["shippingRate"]!["value"]!.GetValue<decimal>());
        Assert.Equal("PL", shipping["shippingDestination"]!["addressCountry"]!.GetValue<string>());
        Assert.Equal(ShippingFacts.HandlingDaysMin, shipping["deliveryTime"]!["handlingTime"]!["minValue"]!.GetValue<int>());
        Assert.Equal(ShippingFacts.HandlingDaysMax, shipping["deliveryTime"]!["handlingTime"]!["maxValue"]!.GetValue<int>());
        Assert.Equal(2, shipping["deliveryTime"]!["transitTime"]!["maxValue"]!.GetValue<int>());

        var big = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny", price: 119.40m) })));
        Assert.Equal(0m, big["offers"]!["shippingDetails"]!["shippingRate"]!["value"]!.GetValue<decimal>());
    }

    [Fact]
    public void Without_photos_there_is_no_image_rather_than_the_logo()
    {
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") }, images: Array.Empty<ProductLdImage>())));
        Assert.False(ld.ContainsKey("image"));
    }

    [Fact]
    public void The_description_is_plain_text()
    {
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") })));
        Assert.Equal("Bawełniane, miękkie.", ld["description"]!.GetValue<string>());
        Assert.Equal("Jeden. Dwa", ShopStructuredData.Plain("<p>Jeden.</p><p>Dwa</p>"));
    }

    [Fact]
    public void The_shop_returns_policy_follows_the_return_window()
    {
        var policy = Json(ShopStructuredData.ReturnPolicy());
        Assert.Equal(ReturnWindow.Days, policy["merchantReturnDays"]!.GetValue<int>());
        Assert.Equal("https://schema.org/MerchantReturnFiniteReturnWindow", policy["returnPolicyCategory"]!.GetValue<string>());
        Assert.Equal("https://schema.org/ReturnFeesCustomerResponsibility", policy["returnFees"]!.GetValue<string>());
        Assert.Equal(ShippingFacts.Countries, policy["applicableCountry"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.False(policy.ContainsKey("returnShippingFeesAmount"));   // only with ReturnShippingFees
    }

    [Fact]
    public void Shipping_service_splits_each_rate_at_its_free_threshold_for_every_country_it_reaches()
    {
        var service = Json(ShopStructuredData.ShippingService(new[] { Paczkomat, Dhl })!);
        var conditions = service["shippingConditions"]!.AsArray();

        // Paczkomat: PL below and from 100 zł; DHL: one condition for each of the 8 countries
        Assert.Equal(2 + ShippingFacts.Countries.Count, conditions.Count);
        var below = conditions[0]!;
        Assert.Equal(9.99m, below["shippingRate"]!["value"]!.GetValue<decimal>());
        Assert.Equal(99.99m, below["orderValue"]!["maxValue"]!.GetValue<decimal>());
        var from = conditions[1]!;
        Assert.Equal(0m, from["shippingRate"]!["value"]!.GetValue<decimal>());
        Assert.Equal(100m, from["orderValue"]!["minValue"]!.GetValue<decimal>());
    }

    [Fact]
    public void No_rates_means_no_shipping_service()
    {
        Assert.Null(ShopStructuredData.ShippingService(Array.Empty<ShippingRateFact>()));
    }

    [Fact]
    public void Shop_text_cannot_close_the_script_element()
    {
        var input = Input(new[] { Variant(1, "M", 7, "Czarny") }) with { Name = "</script><script>alert(1)</script>" };
        var json = ShopStructuredData.ToJson(ShopStructuredData.Product(input));
        Assert.DoesNotContain("</script>", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<", json);
    }

    [Fact]
    public void Empty_fields_never_reach_google_at_any_depth()
    {
        var json = ShopStructuredData.ToJson(new Dictionary<string, object?>
        {
            ["name"] = "Kokomija",
            ["legalName"] = null,
            ["nested"] = new Dictionary<string, object?> { ["keep"] = 1, ["drop"] = null },
            ["list"] = new object?[] { null, "a" }
        });
        Assert.DoesNotContain("null", json);
        Assert.Contains("\"keep\":1", json);
        Assert.Contains("[\"a\"]", json);
    }

    [Fact]
    public void A_rate_for_a_country_the_shop_does_not_serve_reaches_nobody()
    {
        Assert.Empty(new ShippingRateFact("US", "US", 50m, null, 5, 9).Countries);
        Assert.Equal(ShippingFacts.Countries, new ShippingRateFact("All", null, 10m, null, 1, 2).Countries);
    }

    // ---------- A running Promocja ----------

    [Fact]
    public void A_sale_is_the_offer_price_with_its_last_day_and_the_lowest_earlier_price_struck()
    {
        var ends = new DateTime(2026, 12, 10, 23, 0, 0, DateTimeKind.Utc);   // midnight after 10 December in Poland
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny") }) with { Sale = new ProductLdSale(20, ends, 29.85m) }));
        var offer = ld["offers"]!.AsObject();

        Assert.Equal(23.88m, offer["price"]!.GetValue<decimal>());
        Assert.Equal("2026-12-10", offer["priceValidUntil"]!.GetValue<string>());
        var struck = offer["priceSpecification"]!.AsObject();
        Assert.Equal("UnitPriceSpecification", struck["@type"]!.GetValue<string>());
        Assert.Equal("https://schema.org/StrikethroughPrice", struck["priceType"]!.GetValue<string>());
        Assert.Equal(29.85m, struck["price"]!.GetValue<decimal>());
    }

    [Fact]
    public void A_sale_that_is_no_reduction_from_the_lowest_earlier_price_strikes_nothing()
    {
        var ends = new DateTime(2026, 12, 10, 23, 0, 0, DateTimeKind.Utc);
        var ld = Json(ShopStructuredData.Product(Input(new[] { Variant(1, "M", 7, "Czarny"), Variant(2, "L", 7, "Czarny") })
            with { Sale = new ProductLdSale(20, ends, null) }));
        foreach (var variant in ld["hasVariant"]!.AsArray())
        {
            var offer = variant!["offers"]!.AsObject();
            Assert.Equal(23.88m, offer["price"]!.GetValue<decimal>());
            Assert.False(offer.ContainsKey("priceSpecification"));
        }
    }
}
