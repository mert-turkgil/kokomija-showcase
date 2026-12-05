using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Kokomija.Data.Abstract;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.ViewComponents
{
    /// <summary>
    /// The shop assistant in the corner of every storefront page: a guided chat (topic, question, answer) with
    /// typed-question matching, a hand-off to the shop's e-mail and contact form, and a wholesale quote request.
    /// Every answer is built here from the shop's real data (shipping rates, pack sizes, the VIP ladder) or from
    /// resx; nothing is invented. The words travel to js/assistant.js as a JSON island.
    /// </summary>
    public class AssistantViewComponent : ViewComponent
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILocalizationService L;
        private readonly ILocalizedUrlService _urls;
        private readonly IStorefrontNavigationService _navigation;
        private readonly INIPValidationService _nip;
        private readonly IShopInquiryService _inquiries;
        private readonly IPublicCouponService _coupons;
        private readonly ITurnstileService _turnstile;
        private readonly IMemoryCache _cache;

        private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            // Keeps Polish letters readable but still escapes <, > and & for the <script> island
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };

        public AssistantViewComponent(
            IUnitOfWork unitOfWork,
            ILocalizationService localization,
            ILocalizedUrlService urls,
            IStorefrontNavigationService navigation,
            INIPValidationService nip,
            IShopInquiryService inquiries,
            IPublicCouponService coupons,
            ITurnstileService turnstile,
            IMemoryCache cache)
        {
            _unitOfWork = unitOfWork;
            L = localization;
            _urls = urls;
            _navigation = navigation;
            _nip = nip;
            _inquiries = inquiries;
            _coupons = coupons;
            _turnstile = turnstile;
            _cache = cache;
        }

        private record RateFact(string Name, decimal Price, decimal? FreeFrom, int MinDays, int MaxDays, bool PolandOnly);
        private record ShopFacts(IReadOnlyList<RateFact> Rates, IReadOnlyList<int> PackSizes);

        /// <summary>A page that sets this in ViewData shows the assistant inside itself, so the corner one is left out.</summary>
        public const string InlineKey = "AssistantInline";

        /// <param name="inline">True from a page that sets the chat into itself (the FAQ); the layout's call passes nothing.</param>
        public async Task<IViewComponentResult> InvokeAsync(bool inline = false)
        {
            // For shoppers only: not on the admin screens and not in the middle of paying
            var controller = ViewContext.RouteData.Values["controller"]?.ToString() ?? string.Empty;
            if (controller.StartsWith("Admin", StringComparison.OrdinalIgnoreCase) || controller == "Checkout")
                return Content(string.Empty);
            // One assistant per page: where the page has it inline, the corner stays empty
            if (!inline && ViewContext.ViewData[InlineKey] is true)
                return Content(string.Empty);

            var facts = await _cache.GetOrCreateAsync("assistant-facts", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
                return await LoadFactsAsync();
            }) ?? new ShopFacts(Array.Empty<RateFact>(), Array.Empty<int>());

            var inbox = _inquiries.Inbox;
            var contactUrl = _urls.GetContactUrl();
            var ordersUrl = Url.Action("Index", "Account", new { tab = "orders" }) ?? "/";
            var businessUrl = (Url.Action("Index", "Account") ?? "/") + "#business";

            object Link(string labelKey, string href, string icon) => new { label = L[labelKey], href, icon };
            // Keywords are matched as prefixes (assistant.js), so Polish stems ("dostaw", "wycen") cover every ending
            object Item(string id, string question, string answer, string[] keywords, object[]? links = null, string? action = null) =>
                new { id, q = question, a = answer, keywords, links = links ?? Array.Empty<object>(), action };

            var coupons = (await _coupons.GetPublicCouponsAsync())
                .Take(6)
                .Select(CouponTicketText.FromCoupon)
                .Select(c => new
                {
                    code = c.Code,
                    value = CouponTicketText.Value(c),
                    terms = string.Join(" · ", CouponTicketText.Terms(c, L, out _)),
                    description = c.Description
                })
                .ToList();

            var mailLink = Link("Assistant_WriteEmail", $"mailto:{inbox}", "fa-regular fa-envelope");
            var formLink = Link("Assistant_ContactForm", contactUrl, "fa-regular fa-message");

            var topics = new object[]
            {
                new
                {
                    id = "delivery", label = L["Assistant_Topic_Delivery"], icon = "fa-solid fa-truck-fast",
                    items = new[]
                    {
                        Item("delivery-cost", L["Assistant_Q_DeliveryCost"], DeliveryCostAnswer(facts.Rates),
                            new[] { "dostaw", "wysylk", "koszt", "kosztuje", "cena", "kurier", "paczkomat", "inpost", "dhl", "poczta", "darmowa", "shipping", "delivery", "cost", "free", "courier" }),
                        Item("delivery-where", L["Assistant_Q_DeliveryWhere"], L["Assistant_A_DeliveryWhere"],
                            new[] { "kraj", "kraje", "zagranic", "niemiec", "europ", "wysylacie", "country", "countries", "abroad", "germany", "europe", "international" }),
                        Item("delivery-time", L["Assistant_Q_DeliveryTime"], DeliveryTimeAnswer(facts.Rates),
                            new[] { "kiedy", "czas", "dni", "dlugo", "szybko", "dotrze", "when", "time", "days", "long", "arrive" },
                            new[] { Link("Assistant_Link_Orders", ordersUrl, "fa-solid fa-box") })
                    }
                },
                new
                {
                    id = "orders", label = L["Assistant_Topic_Orders"], icon = "fa-solid fa-bag-shopping",
                    items = new[]
                    {
                        Item("pay", L["Assistant_Q_HowToPay"], L["Assistant_A_HowToPay"],
                            new[] { "platno", "zaplac", "placic", "kart", "blik", "przelew", "vat", "faktur", "pay", "payment", "card", "invoice" }),
                        Item("account", L["Assistant_Q_Account"], L["Assistant_A_Account"],
                            new[] { "konto", "konta", "rejestrac", "zaloz", "logowan", "gosc", "account", "register", "sign", "guest", "login" },
                            new[] { Link("Assistant_Link_Register", _urls.GetRegisterUrl(), "fa-solid fa-user-plus"), Link("Assistant_Link_Login", _urls.GetLoginUrl(), "fa-solid fa-right-to-bracket") }),
                        Item("status", L["Assistant_Q_OrderStatus"], L["Assistant_A_OrderStatus"],
                            new[] { "zamowien", "status", "gdzie", "sledz", "przesylk", "paczk", "numer", "order", "where", "tracking", "track", "parcel" },
                            new[] { Link("Assistant_Link_Orders", ordersUrl, "fa-solid fa-box") }),
                        Item("coupon", L["Assistant_Q_Coupon"], L["Assistant_A_Coupon"],
                            new[] { "kod", "kupon", "rabatow", "promocj", "znizk", "code", "coupon", "promo", "voucher" },
                            new[] { Link("Assistant_Link_Cart", Url.Action("Index", "Cart") ?? "/", "fa-solid fa-cart-shopping") })
                    }
                },
                new
                {
                    id = "returns", label = L["Assistant_Topic_Returns"], icon = "fa-solid fa-rotate-left",
                    items = new[]
                    {
                        Item("return", L["Assistant_Q_Return"], L["Assistant_A_Return"],
                            new[] { "zwrot", "zwroc", "oddac", "reklamac", "wymian", "return", "send", "back", "exchange", "complaint" },
                            new[] { Link("Assistant_Link_Orders", ordersUrl, "fa-solid fa-box") }),
                        Item("refund", L["Assistant_Q_Refund"], L["Assistant_A_Refund"],
                            new[] { "pieniadz", "pieniedz", "zwrot", "refund", "money" })
                    }
                },
                new
                {
                    id = "products", label = L["Assistant_Topic_Products"], icon = "fa-solid fa-layer-group",
                    items = new[]
                    {
                        Item("packs", L["Assistant_Q_Packs"], PacksAnswer(facts.PackSizes),
                            new[] { "paczk", "pak", "zestaw", "sztuk", "szt", "pack", "packs", "set", "pieces" },
                            new[] { Link("Assistant_Link_Products", _urls.GetProductsUrl(), "fa-solid fa-shirt") }),
                        Item("size", L["Assistant_Q_Size"], L["Assistant_A_Size"],
                            new[] { "rozmiar", "tabel", "wymiar", "pasuj", "size", "sizes", "fit", "chart", "measure" },
                            new[] { formLink })
                    }
                },
                new
                {
                    id = "business", label = L["Assistant_Topic_Business"], icon = "fa-solid fa-building",
                    items = new[]
                    {
                        Item("wholesale", L["Assistant_Q_Wholesale"], L["Assistant_A_Wholesale"],
                            new[] { "hurt", "firm", "duza", "ilosc", "wycen", "ofert", "wholesale", "bulk", "business", "company", "quote", "offer" },
                            new[] { Link("Assistant_Link_Business", businessUrl, "fa-solid fa-building") }, action: "quote"),
                        Item("business-mode", L["Assistant_Q_BusinessMode"], L["Assistant_A_BusinessMode"],
                            new[] { "nip", "tryb", "firmow", "ceny", "netto", "b2b", "mode", "tax", "prices" },
                            new[] { Link("Assistant_Link_Business", businessUrl, "fa-solid fa-building") }),
                        Item("quote", L["Assistant_Q_Quote"], L["Assistant_Quote_Intro"],
                            new[] { "wycen", "zapytani", "ofertow", "quote", "quotation", "request" }, action: "quote")
                    }
                },
                new
                {
                    id = "discounts", label = L["Assistant_Topic_Discounts"], icon = "fa-solid fa-percent",
                    items = new[]
                    {
                        // The codes that work right now (the same list the product page and the cart show)
                        Item("coupons", L["Assistant_Q_Coupons"], coupons.Count > 0 ? L["Assistant_A_Coupons"] : L["Assistant_A_CouponsNone"],
                            new[] { "kupon", "kod", "rabat", "promocj", "znizk", "obnizk", "coupon", "code", "discount", "promo", "voucher" },
                            action: coupons.Count > 0 ? "coupons" : null),
                        Item("vip", L["Assistant_Q_Vip"], VipAnswer(),
                            new[] { "vip", "rabat", "stal", "poziom", "lojaln", "discount", "loyal", "level", "tier" }),
                        Item("coupon-where", L["Assistant_Q_Coupon"], L["Assistant_A_Coupon"],
                            new[] { "kod", "kupon", "code", "coupon" },
                            new[] { Link("Assistant_Link_Cart", Url.Action("Index", "Cart") ?? "/", "fa-solid fa-cart-shopping") })
                    }
                },
                new
                {
                    id = "contact", label = L["Assistant_Topic_Contact"], icon = "fa-regular fa-envelope",
                    items = new[]
                    {
                        Item("human", L["Assistant_Q_Human"], string.Format(L["Assistant_A_Human"], inbox),
                            new[] { "kontakt", "napisa", "czlowiek", "pracownik", "email", "mail", "telefon", "contact", "human", "person", "write", "phone" },
                            new[] { mailLink, formLink })
                    }
                }
            };

            var quote = await QuoteSettingsAsync();
            var data = new
            {
                strings = new Dictionary<string, string>
                {
                    ["greeting"] = L["Assistant_Greeting"],
                    ["typing"] = L["Assistant_Typing"],
                    ["you"] = L["Assistant_You"],
                    ["pickQuestion"] = L["Assistant_PickQuestion"],
                    ["otherTopic"] = L["Assistant_OtherTopic"],
                    ["anything"] = L["Assistant_Anything"],
                    ["maybe"] = L["Assistant_Maybe"],
                    ["notFound"] = L["Assistant_NotFound"],
                    ["human"] = L["Assistant_Q_Human"],
                    ["quoteStart"] = L["Assistant_Quote_Start"],
                    ["quoteIntro"] = L["Assistant_Quote_Intro"],
                    ["askProducts"] = L["Assistant_Quote_AskProducts"],
                    ["askQuantity"] = L["Assistant_Quote_AskQuantity"],
                    ["askCompany"] = L["Assistant_Quote_AskCompany"],
                    ["askNip"] = L["Assistant_Quote_AskNip"],
                    ["askEmail"] = L["Assistant_Quote_AskEmail"],
                    ["askPhone"] = L["Assistant_Quote_AskPhone"],
                    ["askNote"] = L["Assistant_Quote_AskNote"],
                    ["skip"] = L["Assistant_Quote_Skip"],
                    ["tooShort"] = L["Assistant_Quote_TooShort"],
                    ["badEmail"] = L["Assistant_Quote_BadEmail"],
                    ["badNip"] = L["Assistant_Quote_BadNip"],
                    ["summary"] = L["Assistant_Quote_Summary"],
                    ["send"] = L["Assistant_Quote_Send"],
                    ["sending"] = L["Assistant_Quote_Sending"],
                    ["cancel"] = L["Assistant_Quote_Cancel"],
                    ["cancelled"] = L["Assistant_Quote_Cancelled"],
                    ["consent"] = L["Assistant_Quote_Consent"],
                    ["privacy"] = L["Assistant_Quote_Privacy"],
                    ["failed"] = string.Format(L["Assistant_QuoteFailed"], inbox),
                    ["labelProducts"] = L["Assistant_Quote_LabelProducts"],
                    ["labelQuantity"] = L["Assistant_Quote_LabelQuantity"],
                    ["labelCompany"] = L["Assistant_Quote_LabelCompany"],
                    ["labelNip"] = L["Assistant_Quote_LabelNip"],
                    ["labelEmail"] = L["Assistant_Quote_LabelEmail"],
                    ["labelPhone"] = L["Assistant_Quote_LabelPhone"],
                    ["labelNote"] = L["Assistant_Quote_LabelNote"],
                    ["copy"] = L["Ticket_Copy"],
                    ["copied"] = L["Ticket_Copied"],
                    ["copyFor"] = L["Ticket_CopyFor"],
                    ["placeholder"] = L["Assistant_Placeholder"],
                    ["placeholderAnswer"] = L["Assistant_PlaceholderAnswer"]
                },
                topics,
                contact = new { email = inbox, form = contactUrl, privacy = _urls.GetPrivacyUrl() },
                coupons,
                quote
            };

            return View(new Models.ViewModels.AssistantViewModel
            {
                DataJson = JsonSerializer.Serialize(data, Json),
                ContactUrl = contactUrl,
                Inline = inline
            });
        }

        // ---------- Facts from the database (cached for ten minutes) ----------

        private async Task<ShopFacts> LoadFactsAsync()
        {
            var rates = (await _unitOfWork.ShippingRates.FindAsync(r => r.IsActive))
                .OrderBy(r => r.BasePrice)
                .Select(r => new RateFact(r.Name, r.BasePrice, r.FreeShippingThreshold, r.MinDeliveryDays, r.MaxDeliveryDays,
                    string.Equals(r.CountryCode, "PL", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var packSizes = (await _unitOfWork.Products.FindAsync(p => p.IsActive && p.PackSize > 1))
                .Select(p => p.PackSize)
                .Distinct()
                .Order()
                .ToList();

            return new ShopFacts(rates, packSizes);
        }

        // "100 zł", "9,99 zł"
        private static string Money(decimal value) => value.ToString(value % 1 == 0 ? "C0" : "C2", Polish);

        private string DeliveryCostAnswer(IReadOnlyList<RateFact> rates)
        {
            if (rates.Count == 0)
                return L["Assistant_A_DeliveryCostNone"];

            var lines = rates.Select(r =>
            {
                var line = $"• {r.Name}: {Money(r.Price)}";
                if (r.FreeFrom.HasValue)
                    line += string.Format(L["Assistant_A_FreeFrom"], Money(r.FreeFrom.Value));
                if (r.PolandOnly)
                    line += L["Assistant_A_PolandOnly"];
                return line;
            });
            return L["Assistant_A_DeliveryCostIntro"] + "\n" + string.Join("\n", lines) + "\n" + L["Assistant_A_DeliveryCostOutro"];
        }

        private string DeliveryTimeAnswer(IReadOnlyList<RateFact> rates)
        {
            var timed = rates.Where(r => r.MinDays > 0 && r.MaxDays >= r.MinDays).ToList();
            return timed.Count == 0
                ? L["Assistant_A_DeliveryTimeNone"]
                : string.Format(L["Assistant_A_DeliveryTime"], timed.Min(r => r.MinDays), timed.Max(r => r.MaxDays));
        }

        private string PacksAnswer(IReadOnlyList<int> packSizes)
        {
            if (packSizes.Count == 0)
                return L["Assistant_A_PacksNone"];

            var list = packSizes.Count == 1
                ? packSizes[0].ToString(CultureInfo.CurrentCulture)
                : string.Join(", ", packSizes.Take(packSizes.Count - 1)) + L["Assistant_And"] + packSizes[^1];
            return string.Format(L["Assistant_A_Packs"], list);
        }

        private string VipAnswer()
        {
            var lines = VipTiers.Ladder
                .Reverse()
                .Select(t => t.From <= 0
                    ? string.Format(L["Assistant_A_VipFirst"], L[$"Assistant_Tier_{t.Tier}"], t.Discount.ToString("0", CultureInfo.CurrentCulture))
                    : string.Format(L["Assistant_A_VipFrom"], L[$"Assistant_Tier_{t.Tier}"], Money(t.From), t.Discount.ToString("0", CultureInfo.CurrentCulture)))
                .Select(line => "• " + line);
            return L["Assistant_A_VipIntro"] + "\n" + string.Join("\n", lines);
        }

        // ---------- Quote request ----------

        private async Task<object> QuoteSettingsAsync()
        {
            var categories = (await _navigation.GetAllCategoriesAsync()).Select(c => c.Name).ToList();

            string? email = null, company = null, nip = null;
            if (User.Identity?.IsAuthenticated == true)
            {
                var principal = UserClaimsPrincipal;
                email = principal.FindFirstValue(ClaimTypes.Email) ?? principal.FindFirstValue(ClaimTypes.Name);
                var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!string.IsNullOrEmpty(userId))
                {
                    var profile = await _nip.GetBusinessProfileAsync(userId);
                    if (profile is { IsVerified: true })
                    {
                        company = profile.CompanyName;
                        nip = profile.NIP;
                    }
                }
            }

            return new
            {
                endpoint = Url.Action("Quote", "Assistant") ?? "/assistant/quote",
                siteKey = _turnstile.IsEnabled ? _turnstile.SiteKey : string.Empty,
                categories,
                quantities = new[] { L["Assistant_Quote_Qty1"], L["Assistant_Quote_Qty2"], L["Assistant_Quote_Qty3"], L["Assistant_Quote_Qty4"] },
                prefill = new { email, company, nip }
            };
        }
    }
}
