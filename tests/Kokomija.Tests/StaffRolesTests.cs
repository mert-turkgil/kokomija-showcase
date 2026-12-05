using System.Reflection;
using System.Security.Claims;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// Who may open what in the panel (StaffRoles): the developer is Root and the configured e-mail, both; a Redaktor gets the
/// content pages only. The controller test walks every Admin* controller, so a new page can't be left open by mistake.
/// </summary>
public class StaffRolesTests
{
    private const string DeveloperEmail = "dev@example.test";

    private static ClaimsPrincipal Person(string? email, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "u1") };
        if (email != null)
        {
            claims.Add(new Claim(ClaimTypes.Name, email));
            claims.Add(new Claim(ClaimTypes.Email, email));
        }
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    [Fact]
    public void The_developer_is_root_with_the_configured_email()
    {
        Assert.True(StaffRoles.IsDeveloper(Person(DeveloperEmail, StaffRoles.Root), DeveloperEmail));
        Assert.True(StaffRoles.IsDeveloper(Person("DEV@Example.test", StaffRoles.Root), " dev@example.test "));
    }

    [Fact]
    public void A_root_role_on_another_account_is_not_the_developer()
    {
        Assert.False(StaffRoles.IsDeveloper(Person("someone@example.test", StaffRoles.Root), DeveloperEmail));
    }

    [Fact]
    public void The_developers_email_without_the_root_role_is_not_the_developer()
    {
        Assert.False(StaffRoles.IsDeveloper(Person(DeveloperEmail, StaffRoles.Admin), DeveloperEmail));
        Assert.False(StaffRoles.IsDeveloper(Person(DeveloperEmail), DeveloperEmail));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void With_no_developer_email_configured_nobody_is_the_developer(string? configured)
    {
        Assert.False(StaffRoles.IsDeveloper(Person(DeveloperEmail, StaffRoles.Root), configured));
    }

    [Fact]
    public void A_signed_out_visitor_is_nobody()
    {
        var visitor = new ClaimsPrincipal(new ClaimsIdentity());
        Assert.False(StaffRoles.IsDeveloper(visitor, DeveloperEmail));
        Assert.False(StaffRoles.IsStaff(visitor));
        Assert.False(StaffRoles.IsStaff(null));
    }

    [Fact]
    public void An_editor_is_staff_but_not_the_shops_staff()
    {
        var editor = Person("editor@example.test", StaffRoles.Editor);
        Assert.True(StaffRoles.IsStaff(editor));
        Assert.False(StaffRoles.IsShopStaff(editor));

        Assert.True(StaffRoles.IsShopStaff(Person("owner@example.test", StaffRoles.Admin)));
        Assert.False(StaffRoles.IsStaff(Person("buyer@example.test", "Customer", "VIPGold")));
    }

    [Fact]
    public void Role_names_from_the_database_count_the_same()
    {
        Assert.True(StaffRoles.AnyStaff(new[] { "Customer", "Editor" }));
        Assert.True(StaffRoles.AnyStaff(new[] { "admin" }));
        Assert.False(StaffRoles.AnyStaff(new[] { "Customer", "Business", "Manager" }));
    }

    [Fact]
    public void Stripe_events_are_kept_as_long_as_stripe_keeps_them()
    {
        Assert.Equal(TimeSpan.FromDays(30), StripeEventRules.KeepFor);
        Assert.Equal(30, StripeEventRules.Shown);
    }

    // ---------- Every admin page carries the right lock ----------

    private static readonly string[] ContentControllers = { "AdminBlog", "AdminBanner", "AdminShopMenu", "AdminNewsletter", "AdminReviews" };
    private static readonly string[] OrderControllers = { "AdminOrders", "AdminReturns" };
    private static readonly string[] ServiceControllers = { "AdminSupport" };
    private static readonly string[] PanelControllers = { "Admin" };
    private static readonly string[] DeveloperControllers = { "AdminDeveloper", "AdminStripeEvents", "AdminErrors" };

    private static IEnumerable<Type> AdminControllers() =>
        typeof(Kokomija.Controllers.AdminController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract && t.Name.StartsWith("Admin") && t.Name.EndsWith("Controller"));

    private static string Short(Type t) => t.Name[..^"Controller".Length];

    [Fact]
    public void Every_admin_page_is_locked_to_its_role()
    {
        var controllers = AdminControllers().ToList();
        Assert.True(controllers.Count > 20, "the admin controllers were not found");

        foreach (var controller in controllers)
        {
            var name = Short(controller);
            var locks = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
            var single = Assert.Single(locks);

            if (DeveloperControllers.Contains(name))
            {
                Assert.True(single.Policy == StaffRoles.DeveloperPolicy && single.Roles == null, name + " must be the developer's only");
            }
            else if (ContentControllers.Contains(name))
            {
                Assert.True(single.Roles == StaffRoles.Content, name + " must admit the Redaktor");
            }
            else if (OrderControllers.Contains(name))
            {
                Assert.True(single.Roles == StaffRoles.Orders, name + " must admit packing and customer service");
            }
            else if (ServiceControllers.Contains(name))
            {
                Assert.True(single.Roles == StaffRoles.Service, name + " must admit customer service");
            }
            else if (PanelControllers.Contains(name))
            {
                Assert.True(single.Roles == StaffRoles.Panel, name + " is everyone's start page");
            }
            else
            {
                Assert.True(single.Roles == StaffRoles.Shop, name + " must be the shop's staff only (" + single.Roles + ")");
            }
        }
    }

    [Fact]
    public void No_admin_action_opens_wider_than_its_page()
    {
        foreach (var controller in AdminControllers())
        {
            var actions = controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            foreach (var action in actions)
            {
                var where = Short(controller) + "." + action.Name;

                // The carrier's webhook is the one door without a sign-in: it checks the carrier's own signature
                if (action.GetCustomAttribute<AllowAnonymousAttribute>() != null)
                    Assert.Equal("Admin.CarrierWebhook", where);

                foreach (var extra in action.GetCustomAttributes<AuthorizeAttribute>())
                    Assert.False((extra.Roles ?? string.Empty).Contains(StaffRoles.Editor), where + " must not admit the Redaktor");
            }
        }
    }

    // ---------- Packing and customer service (8.6) ----------

    [Theory]
    [InlineData("AdminOrders", "Refund", StaffRoles.Shop)]
    [InlineData("AdminOrders", "Cancel", StaffRoles.Shop)]
    [InlineData("AdminReturns", "Approve", StaffRoles.Shop)]
    [InlineData("AdminReturns", "Reject", StaffRoles.Shop)]
    [InlineData("AdminOrders", "Ship", StaffRoles.Packing)]
    [InlineData("AdminOrders", "LabelRequest", StaffRoles.Packing)]
    [InlineData("AdminOrders", "Tracking", StaffRoles.Packing)]
    [InlineData("AdminOrders", "Delivered", StaffRoles.Packing)]
    public void Money_is_the_shops_own_staffs_and_parcels_are_packings(string controller, string action, string roles)
    {
        var method = AdminControllers().Single(t => Short(t) == controller).GetMethods().Single(m => m.Name == action);
        Assert.Equal(roles, Assert.Single(method.GetCustomAttributes<AuthorizeAttribute>()).Roles);
    }

    [Fact]
    public void Every_button_on_the_order_pages_names_who_may_press_it()
    {
        // Packing and customer service open these pages: a new button there must say whose it is, or it would be theirs too.
        // Only "the parcel arrived" is for everyone who sees returns.
        foreach (var controller in AdminControllers().Where(t => OrderControllers.Contains(Short(t))))
        {
            foreach (var action in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                         .Where(m => m.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpPostAttribute>() != null))
            {
                var where = Short(controller) + "." + action.Name;
                if (where == "AdminReturns.Arrived") continue;
                Assert.True(action.GetCustomAttributes<AuthorizeAttribute>().Any(), where + " needs its own lock");
            }
        }
    }

    [Fact]
    public void Packing_and_customer_service_are_staff_with_their_own_jobs()
    {
        var packer = Person("packer@example.test", StaffRoles.Packer);
        var support = Person("help@example.test", StaffRoles.Support);

        Assert.True(StaffRoles.IsStaff(packer));
        Assert.False(StaffRoles.IsShopStaff(packer));
        Assert.True(StaffRoles.Allows(packer, StaffRoles.Packing));
        Assert.True(StaffRoles.Allows(packer, StaffRoles.Orders));
        Assert.False(StaffRoles.Allows(packer, StaffRoles.Service));
        Assert.False(StaffRoles.Allows(packer, StaffRoles.Content));

        Assert.True(StaffRoles.Allows(support, StaffRoles.Service));
        Assert.True(StaffRoles.Allows(support, StaffRoles.Orders));
        Assert.False(StaffRoles.Allows(support, StaffRoles.Packing));
        Assert.False(StaffRoles.Allows(support, StaffRoles.Shop));
        Assert.True(StaffRoles.AnyStaff(new[] { "Customer", "Support" }));
    }

    [Fact]
    public void Each_person_has_one_level_and_only_root_gives_the_shops_admin()
    {
        Assert.Equal(PanelAccess.Packer, PanelAccess.Of(new[] { "Customer", "Packer" }));
        Assert.Equal(PanelAccess.Admin, PanelAccess.Of(new[] { "Editor", "admin" }));
        Assert.Equal(PanelAccess.None, PanelAccess.Of(new[] { "Customer", "VIPGold" }));

        Assert.True(PanelAccess.MayGive(viewerIsRoot: false, PanelAccess.None, PanelAccess.Support));
        Assert.True(PanelAccess.MayGive(viewerIsRoot: false, PanelAccess.Packer, PanelAccess.Editor));
        Assert.False(PanelAccess.MayGive(viewerIsRoot: false, PanelAccess.None, PanelAccess.Admin));
        Assert.False(PanelAccess.MayGive(viewerIsRoot: false, PanelAccess.Admin, PanelAccess.None));
        Assert.True(PanelAccess.MayGive(viewerIsRoot: true, PanelAccess.Admin, PanelAccess.Packer));

        Assert.DoesNotContain(PanelAccess.Admin, PanelAccess.Offered(viewerIsRoot: false));
        Assert.Equal(5, PanelAccess.Offered(viewerIsRoot: true).Count());
        Assert.False(PanelAccess.IsLevel("root"));
    }
}
