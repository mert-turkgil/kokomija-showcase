using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>
    /// The admin side menu, one group per permission (<see cref="StaffRoles"/>): the daily work always open, then groups
    /// that fold: sales and the catalogue (the shop's staff), the site's content (staff and the Redaktor), settings and
    /// "more" for the rarely needed tools. The rest of the team sees Start and their own jobs, unfolded: a Redaktor the content,
    /// packing the orders and returns, customer service the messages, orders and returns. The developer group shows
    /// only to the developer account (the same policy as its pages). A folded group opens by itself on one of its pages and
    /// shows the total waiting inside it, so nothing waiting hides. Badges come from AdminWorkService. Rendered by _AdminLayout.
    /// </summary>
    public class AdminNavViewComponent : ViewComponent
    {
        private readonly IAdminWorkService _work;
        private readonly IDeveloperRequestService _requests;

        public AdminNavViewComponent(IAdminWorkService work, IDeveloperRequestService requests)
        {
            _work = work;
            _requests = requests;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var counts = await _work.GetCountsAsync();
            var shop = StaffRoles.IsShopStaff(UserClaimsPrincipal);
            var developer = await HttpContext.IsDeveloperAsync();
            var controller = ViewContext.RouteData.Values["controller"]?.ToString() ?? string.Empty;
            // Editing a product belongs under "Products"
            if (controller == "AdminProductEdit") controller = "AdminProduct";
            var action = ViewContext.RouteData.Values["action"]?.ToString() ?? string.Empty;
            var tab = HttpContext.Request.Query["tab"].ToString();

            AdminNavItem Item(string key, string icon, string ctrl, string act, int badge = 0, string? itemTab = null, params string[] alsoActions)
            {
                var url = Url.Action(act, ctrl, itemTab == null ? null : new { tab = itemTab }) ?? "#";
                var current = string.Equals(controller, ctrl, StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(action, act, StringComparison.OrdinalIgnoreCase) || alsoActions.Contains(action, StringComparer.OrdinalIgnoreCase))
                    && (itemTab == null || string.Equals(tab, itemTab, StringComparison.OrdinalIgnoreCase));
                return new AdminNavItem(key, icon, url, current, badge);
            }

            var sections = new List<AdminNavSection>
            {
                new(null, null, false, new[]
                {
                    Item("AdminNav_Dashboard", "fa-house", "Admin", "Index"),
                }),
            };

            // The site's content, for the shop's staff and the Redaktor. For a Redaktor it is the whole menu, so it stays open.
            var content = new AdminNavSection("AdminNav_ContentGroup", "content", shop, new[]
            {
                // One page for the home page's pictures: the banner and the wardrobes (8.4 step 4)
                Item("AdminNav_Banner", "fa-images", "AdminBanner", "Index", 0, null, "Create", "Edit", "Save",
                    "Doors", "DoorItems", "DoorCategories", "DoorUpload", "DoorFromProduct", "DoorRemove", "RequestObject"),
                // Which categories are in the top bar and on the home page, each with its favourite product
                Item("AdminNav_ShopMenu", "fa-bars", "AdminShopMenu", "Index", 0, null, "SaveTopBar", "SaveHome"),
                Item("AdminNav_Blog", "fa-newspaper", "AdminBlog", "Index", 0, null, "Create", "Edit", "Save"),
                Item("AdminNav_Newsletter", "fa-paper-plane", "AdminNewsletter", "Index", 0, null, "Compose", "Preview"),
                Item("AdminNav_Reviews", "fa-star", "AdminReviews", "Index", counts.ReviewsWaiting),
            });

            if (!shop)
            {
                var user = UserClaimsPrincipal;
                var jobs = new List<AdminNavItem>();
                if (StaffRoles.Allows(user, StaffRoles.Orders))
                    jobs.Add(Item("AdminNav_Orders", "fa-box", "AdminOrders", "Index", counts.OrdersToShip, null, "Details", "PackingSlip"));
                if (StaffRoles.Allows(user, StaffRoles.Service))
                    jobs.Add(Item("AdminNav_Support", "fa-comments", "AdminSupport", "Index", counts.SupportWaiting, null, "Ticket"));
                if (StaffRoles.Allows(user, StaffRoles.Orders))
                    jobs.Add(Item("AdminNav_Returns", "fa-rotate-left", "AdminReturns", "Index", counts.ReturnsWaiting, null, "Details"));
                if (jobs.Count > 0) sections.Add(new AdminNavSection("AdminNav_Daily", "daily", false, jobs));
                if (StaffRoles.Allows(user, StaffRoles.Content)) sections.Add(content);
                return View(new AdminNavViewModel(sections, counts));
            }

            sections.AddRange(new[]
            {
                // What staff do most days: always open
                new AdminNavSection("AdminNav_Daily", "daily", false, new[]
                {
                    Item("AdminNav_Orders", "fa-box", "AdminOrders", "Index", counts.OrdersToShip, null, "Details", "PackingSlip"),
                    Item("AdminNav_Support", "fa-comments", "AdminSupport", "Index", counts.SupportWaiting, null, "Ticket"),
                    Item("AdminNav_Returns", "fa-rotate-left", "AdminReturns", "Index", counts.ReturnsWaiting, null, "Details"),
                    Item("AdminNav_Products", "fa-shirt", "AdminProduct", "Index", counts.OutOfStock),
                    Item("AdminNav_AddProduct", "fa-circle-plus", "AdminNewProduct", "Index", 0, null, "Step", "Published"),
                }),
                new AdminNavSection("AdminNav_SalesGroup", "sales", true, new[]
                {
                    Item("AdminNav_Coupons", "fa-ticket", "AdminCoupons", "Index", 0, null, "Create", "Edit", "Save", "Bulk"),
                    Item("AdminNav_Promotions", "fa-percent", "AdminPromotions", "Index", 0, null, "Create", "Edit", "Save"),
                    Item("AdminNav_Customers", "fa-users", "AdminUser", "Index", 0, null, "Edit"),
                    Item("AdminNav_PaymentQr", "fa-cash-register", "AdminPaymentQr", "Index", 0, null, "Create", "Show"),
                    Item("AdminNav_Money", "fa-chart-line", "AdminMoney", "Index"),
                }),
                new AdminNavSection("AdminNav_CatalogueGroup", "catalogue", true, new[]
                {
                    Item("AdminNav_Categories", "fa-folder-tree", "AdminCategories", "Index", 0, null, "Create", "Edit", "Save"),
                    Item("AdminNav_SizesColours", "fa-palette", "AdminSizesColours", "Index", 0, null, "CreateColour", "EditColour", "SaveColour", "CreateSize", "EditSize", "SaveSize"),
                    Item("AdminNav_QrLinks", "fa-qrcode", "AdminQrLink", "Index", 0, null, "Create", "Show"),
                }),
                content,
                new AdminNavSection("AdminNav_SettingsGroup", "settings", true, new[]
                {
                    Item("AdminNav_Delivery", "fa-truck", "AdminShipping", "Index", 0, null, "CreateRate", "EditRate", "SaveRate"),
                    Item("AdminNav_Company", "fa-building", "AdminCompany", "Index", 0, null, "Save"),
                    // Who works in the panel and who did what (8.6)
                    Item("AdminNav_Team", "fa-user-group", "AdminTeam", "Index"),
                    Item("AdminNav_Settings", "fa-gear", "AdminSettings", "Index"),
                }),
                // Tools most staff never need: carriers' keys, the shop's wording, the e-mail log
                new AdminNavSection("AdminNav_More", "more", true, new[]
                {
                    Item("AdminNav_Carriers", "fa-truck-ramp-box", "AdminShipping", "Carriers", 0, null, "CreateCarrier", "EditCarrier", "SaveCarrier"),
                    Item("AdminNav_Translations", "fa-language", "AdminTranslations", "Index"),
                    Item("AdminNav_EmailLog", "fa-envelope-circle-check", "AdminEmailLog", "Index", counts.EmailsFailed),
                }),
            });

            if (developer)
            {
                // What the shop's staff asked for (a new 3D object): counted only for the developer
                var asked = await _requests.WaitingCountAsync();
                sections.Add(new("AdminNav_Developer", "developer", true, new[]
                {
                    Item("AdminNav_DevRequests", "fa-inbox", "AdminDeveloper", "Requests", asked, null, "RequestDone"),
                    Item("AdminNav_Commission", "fa-hand-holding-dollar", "AdminDeveloper", "Index", 0, null, "SaveRate"),
                    Item("AdminNav_Earnings", "fa-coins", "AdminDeveloper", "Earnings"),
                    Item("AdminNav_StripeEvents", "fa-bolt", "AdminStripeEvents", "Index"),
                    Item("AdminNav_Errors", "fa-triangle-exclamation", "AdminErrors", "Index", 0, null, "Resolve"),
                }));
            }

            return View(new AdminNavViewModel(sections, counts));
        }
    }

    public record AdminNavItem(string LabelKey, string Icon, string Url, bool IsCurrent, int Badge);

    /// <param name="TitleKey">Null for the first group (the start page), which has no heading.</param>
    /// <param name="Key">The group's name for remembering whether it was left open (js/admin/admin.js).</param>
    /// <param name="Folds">A group that folds; it is open when it holds the current page.</param>
    public record AdminNavSection(string? TitleKey, string? Key, bool Folds, IReadOnlyList<AdminNavItem> Items)
    {
        public bool HoldsCurrent => Items.Any(i => i.IsCurrent);
        public int Waiting => Items.Sum(i => i.Badge);
    }

    public record AdminNavViewModel(IReadOnlyList<AdminNavSection> Sections, AdminWorkCounts Counts);
}
