using System.Security.Claims;

namespace Kokomija.Services
{
    /// <summary>
    /// Who may open which part of the shop panel. Five roles, from the most to the least:
    /// <list type="bullet">
    /// <item><b>Root</b> is the platform developer. The developer pages (commission, earnings, Stripe events) need more than the
    /// role: the account must also be the one named in <c>Developer:Email</c> (<see cref="IsDeveloper"/>), so a Root role given
    /// to anyone else opens nothing of the developer's.</item>
    /// <item><b>Admin</b> is the shop owner and the shop's staff: sales, the catalogue, content and settings.</item>
    /// <item><b>Editor</b> ("Redaktor") makes content: home page photos, the blog, newsletter announcements and reviews. No
    /// orders, customers, money or settings.</item>
    /// <item><b>Packer</b> ("Pakowanie i wysyłka") packs and sends orders: the order list and page, the packing slip, the
    /// parcel's number and label, and returns that arrive. No refunds, customers' accounts, products or settings.</item>
    /// <item><b>Support</b> ("Obsługa klienta") answers customers' messages, reads their orders and returns, and marks a
    /// returned parcel arrived. No refunds, packing, customers' accounts, products or settings.</item>
    /// </list>
    /// Controllers use <see cref="Shop"/>, <see cref="Content"/>, <see cref="Orders"/>, <see cref="Service"/>, <see cref="Panel"/>
    /// or <see cref="DeveloperPolicy"/>; an action inside may add <see cref="Packing"/> or <see cref="Shop"/>. The menu follows the
    /// same rules. Each person works on their own account (one login each), and what they change is recorded (StaffAction).
    /// </summary>
    public static class StaffRoles
    {
        public const string Root = "Root";
        public const string Admin = "Admin";
        public const string Editor = "Editor";
        public const string Packer = "Packer";
        public const string Support = "Support";

        /// <summary>The whole shop panel: orders, money, products, customers, settings.</summary>
        public const string Shop = Root + "," + Admin;

        /// <summary>The content pages: home page photos, blog, newsletter, reviews.</summary>
        public const string Content = Root + "," + Admin + "," + Editor;

        /// <summary>Orders and returns to read, and the parcels in and out: the shop, packing and customer service.</summary>
        public const string Orders = Root + "," + Admin + "," + Packer + "," + Support;

        /// <summary>Sending a parcel: shipped, its number and label, delivered (an action inside <see cref="Orders"/>).</summary>
        public const string Packing = Root + "," + Admin + "," + Packer;

        /// <summary>Customers' messages.</summary>
        public const string Service = Root + "," + Admin + "," + Support;

        /// <summary>Everyone who works in the panel: the start page.</summary>
        public const string Panel = Root + "," + Admin + "," + Editor + "," + Packer + "," + Support;

        /// <summary>The developer pages: <see cref="Root"/> and the account named in <c>Developer:Email</c>.</summary>
        public const string DeveloperPolicy = "Developer";

        /// <summary>Every role that works in the panel.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Root, Admin, Editor, Packer, Support };

        /// <summary>Anyone who works in the panel; their session ends with the browser.</summary>
        public static bool IsStaff(ClaimsPrincipal? user) => user != null && All.Any(user.IsInRole);

        /// <summary>The shop's own staff (orders, customers' data, money), not a content editor.</summary>
        public static bool IsShopStaff(ClaimsPrincipal? user) => user != null && (user.IsInRole(Root) || user.IsInRole(Admin));

        /// <summary>True when the person holds one of the roles in a list such as <see cref="Packing"/>.</summary>
        public static bool Allows(ClaimsPrincipal? user, string roles) =>
            user != null && roles.Split(',').Any(user.IsInRole);

        /// <summary>True from the role names an account holds (UserManager.GetRolesAsync), for code that has no principal.</summary>
        public static bool AnyStaff(IEnumerable<string> roles) => roles.Any(r => All.Contains(r, StringComparer.OrdinalIgnoreCase));

        /// <summary>
        /// The developer: the Root role and the configured developer e-mail, both. With no e-mail configured nobody is the
        /// developer: the pages stay closed rather than open to any Root.
        /// </summary>
        public static bool IsDeveloper(ClaimsPrincipal? user, string? developerEmail)
        {
            if (user?.Identity?.IsAuthenticated != true || !user.IsInRole(Root) || string.IsNullOrWhiteSpace(developerEmail))
                return false;

            var wanted = developerEmail.Trim();
            var email = user.FindFirst(ClaimTypes.Email)?.Value ?? user.Identity.Name;
            return string.Equals(email?.Trim(), wanted, StringComparison.OrdinalIgnoreCase);
        }
    }
}
