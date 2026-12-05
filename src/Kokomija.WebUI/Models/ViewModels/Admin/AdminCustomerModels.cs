using Kokomija.Services;

namespace Kokomija.Models.ViewModels.Admin
{
    public class AdminCustomersViewModel
    {
        public string Tab { get; set; } = "all";
        public string? Query { get; set; }
        public int All { get; set; }
        public int Business { get; set; }
        public int Blocked { get; set; }
        public int Staff { get; set; }
        public int Page { get; set; }
        public int Pages { get; set; }
        public List<AdminCustomerRow> Rows { get; set; } = new();
    }

    /// <param name="Company">Company name, when the customer has a business profile.</param>
    public record AdminCustomerRow(string Id, string Name, string Email, int Orders, decimal Spent, string VipTier, DateTime JoinedAt,
        bool Blocked, string? Company, bool CompanyVerified, bool IsStaff);

    public class AdminCustomerViewModel
    {
        public string Id { get; set; } = string.Empty;
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? PhoneNumber { get; set; }
        public string Email { get; set; } = string.Empty;
        public bool EmailConfirmed { get; set; }
        public DateTime JoinedAt { get; set; }
        public DateTime? LastLogin { get; set; }
        public string VipTier { get; set; } = "None";
        public decimal TotalSpent { get; set; }
        public DateTimeOffset? BlockedUntil { get; set; }
        public bool IsRoot { get; set; }
        public bool IsAdmin { get; set; }
        public bool ViewerIsRoot { get; set; }
        public bool IsSelf { get; set; }
        public int ReviewCount { get; set; }
        public List<AdminCustomerOrder> Orders { get; set; } = new();
        public List<AdminCustomerCoupon> Coupons { get; set; } = new();
        public AdminCustomerCompany? Company { get; set; }
        public Dictionary<string, string> Errors { get; set; } = new();

        public bool IsBlocked => BlockedUntil > DateTimeOffset.UtcNow;
        /// <summary>Staff accounts are for Root to manage; the shop's staff can't lock each other out.</summary>
        public bool CanManage => !IsRoot && !IsSelf && (ViewerIsRoot || !IsAdmin);

        /// <summary>Panel access is set here for anyone but Root and yourself; an admin's only by Root.</summary>
        public bool CanSetAccess => CanManage;

        /// <summary>The account's panel access today, as <see cref="PanelAccess"/>.</summary>
        public string Access { get; set; } = PanelAccess.None;
    }

    /// <summary>
    /// The levels of panel access an account can be given (AdminUser/SetAccess), one per person, each one role (StaffRoles):
    /// a customer, packing and sending, customer service, Redaktor, or the whole shop panel. The shop's staff give or take the
    /// first four; only Root makes someone the shop's admin, or takes it away.
    /// </summary>
    public static class PanelAccess
    {
        public const string None = "none";
        public const string Packer = "packer";
        public const string Support = "support";
        public const string Editor = "editor";
        public const string Admin = "admin";

        /// <summary>In the order the page offers them, each with its role (none has none).</summary>
        public static readonly IReadOnlyList<(string Level, string? Role)> Levels = new (string, string?)[]
        {
            (None, null), (Packer, StaffRoles.Packer), (Support, StaffRoles.Support), (Editor, StaffRoles.Editor), (Admin, StaffRoles.Admin),
        };

        public static bool IsLevel(string? level) => Levels.Any(l => l.Level == level);

        /// <summary>An account's level from its roles; with more than one (set by hand), the widest.</summary>
        public static string Of(IEnumerable<string> roles)
        {
            var held = new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase);
            foreach (var (level, role) in new[] { (Admin, StaffRoles.Admin), (Support, StaffRoles.Support), (Packer, StaffRoles.Packer), (Editor, StaffRoles.Editor) })
                if (held.Contains(role)) return level;
            return None;
        }

        /// <summary>Who may move someone from one level to another: the shop's admin level is Root's to give or take.</summary>
        public static bool MayGive(bool viewerIsRoot, string current, string wanted) =>
            viewerIsRoot || (current != Admin && wanted != Admin);

        /// <summary>The levels a viewer can offer.</summary>
        public static IEnumerable<string> Offered(bool viewerIsRoot) =>
            Levels.Select(l => l.Level).Where(l => viewerIsRoot || l != Admin);
    }

    public record AdminCustomerOrder(int Id, string Number, DateTime PlacedAt, decimal Total, string OrderStatus, string PaymentStatus);

    public record AdminCustomerCoupon(int Id, string Code, string Value, bool IsActive, DateTime? Until, int Used);

    public record AdminCustomerCompany(string Nip, string Name, string? Regon, string? Address, bool IsVerified, DateTime? VerifiedAt, bool BusinessModeOn);
}
