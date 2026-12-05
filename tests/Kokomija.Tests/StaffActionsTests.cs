using System.Security.Claims;
using Kokomija.Controllers;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>The record of who did what in the panel (StaffActionRecorder, StaffActivity, StaffActionRules).</summary>
public sealed class StaffActionsTests : IDisposable
{
    private readonly ServiceProvider _services;

    public StaffActionsTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        collection.AddScoped<IUnitOfWork, UnitOfWork>();
        collection.AddScoped<IStaffActivity, StaffActivity>();
        _services = collection.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    private static ClaimsPrincipal Person(string id, string email, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, id), new(ClaimTypes.Name, email), new(ClaimTypes.Email, email) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    /// <summary>A button pressed on an admin page: the request, the action that ran, its arguments and what it answered.</summary>
    private static (ActionExecutingContext Before, ActionExecutedContext After) Press(
        Type controller, string action, ClaimsPrincipal user, IActionResult result, string method = "POST",
        string? referer = "https://kokomija.com/AdminOrders/Details/5", params (string Name, object? Value)[] arguments)
    {
        var http = new DefaultHttpContext { User = user };
        http.Request.Method = method;
        http.Request.Host = new HostString("kokomija.com");
        if (referer != null) http.Request.Headers.Referer = referer;

        var descriptor = new ControllerActionDescriptor
        {
            ControllerName = controller.Name[..^"Controller".Length],
            ActionName = action,
            MethodInfo = controller.GetMethods().First(m => m.Name == action),
            ControllerTypeInfo = System.Reflection.IntrospectionExtensions.GetTypeInfo(controller),
        };
        var context = new ActionContext(http, new RouteData(), descriptor, new ModelStateDictionary());
        var before = new ActionExecutingContext(context, new List<IFilterMetadata>(),
            arguments.ToDictionary(a => a.Name, a => a.Value), controller: null!);
        var after = new ActionExecutedContext(context, new List<IFilterMetadata>(), controller: null!) { Result = result };
        return (before, after);
    }

    private static readonly ClaimsPrincipal Packer = Person("u-packer", "ania@example.test", StaffRoles.Packer);

    [Fact]
    public void A_staff_members_button_is_recorded_with_what_it_was_done_on()
    {
        var (before, after) = Press(typeof(AdminOrdersController), "Ship", Packer, new RedirectToActionResult("Details", null, null),
            arguments: new[] { ("id", (object?)5), ("carrierId", (object?)2) });

        var entry = StaffActionRecorder.Entry(before, after, StaffActionRules.Target(before.ActionArguments));

        Assert.NotNull(entry);
        Assert.Equal(("u-packer", "ania@example.test", "AdminOrders", "Ship", "5", "/AdminOrders/Details/5"),
            (entry!.UserId, entry.UserName, entry.Area, entry.Action, entry.TargetId, entry.Page));
    }

    [Fact]
    public void Reading_customers_lookups_and_another_sites_address_are_left_out()
    {
        var done = new RedirectResult("/");
        var (get, getAfter) = Press(typeof(AdminOrdersController), "Details", Packer, new ViewResult(), method: "GET");
        Assert.Null(StaffActionRecorder.Entry(get, getAfter, "5"));

        var customer = Person("u-buyer", "buyer@example.test", "Customer");
        var (post, postAfter) = Press(typeof(AdminOrdersController), "Ship", customer, done);
        Assert.Null(StaffActionRecorder.Entry(post, postAfter, "5"));

        // A label sheet printed changes nothing ([NotRecorded])
        var (print, printAfter) = Press(typeof(AdminLabelsController), "Print", Person("u-owner", "owner@example.test", StaffRoles.Admin), done);
        Assert.Null(StaffActionRecorder.Entry(print, printAfter, "3"));

        var (away, awayAfter) = Press(typeof(AdminOrdersController), "Ship", Packer, done, referer: "https://elsewhere.example/AdminOrders/Details/5");
        Assert.Null(StaffActionRecorder.Entry(away, awayAfter, "5")!.Page);
    }

    public class FormWithErrors
    {
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    [Fact]
    public void Only_a_button_that_went_through_counts()
    {
        Assert.True(StaffActionRecorder.WentThrough(new RedirectToActionResult("Index", null, null), modelValid: true));
        Assert.True(StaffActionRecorder.WentThrough(new JsonResult(new { ok = true }), modelValid: true));
        Assert.False(StaffActionRecorder.WentThrough(new ForbidResult(), modelValid: true));
        Assert.False(StaffActionRecorder.WentThrough(new NotFoundResult(), modelValid: true));
        Assert.False(StaffActionRecorder.WentThrough(new BadRequestObjectResult("no"), modelValid: true));
        Assert.False(StaffActionRecorder.WentThrough(new ViewResult(), modelValid: false));

        // The panel's forms keep their errors in the model: shown again with them, nothing was saved
        var data = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary());
        data.Model = new FormWithErrors { Errors = { ["Prefix"] = "wrong" } };
        Assert.False(StaffActionRecorder.WentThrough(new ViewResult { ViewData = data }, modelValid: true));
        data.Model = new FormWithErrors();
        Assert.True(StaffActionRecorder.WentThrough(new ViewResult { ViewData = data }, modelValid: true));
    }

    [Fact]
    public void The_target_is_the_first_id_the_action_names()
    {
        Assert.Equal("12", StaffActionRules.Target(new Dictionary<string, object?> { ["id"] = 12, ["orderId"] = 3 }));
        Assert.Equal("3", StaffActionRules.Target(new Dictionary<string, object?> { ["id"] = 0, ["orderId"] = 3 }));
        Assert.Equal("ab-1", StaffActionRules.Target(new Dictionary<string, object?> { ["Id"] = "ab-1" }));
        Assert.Null(StaffActionRules.Target(new Dictionary<string, object?> { ["text"] = "hello" }));
        Assert.Equal("Activity_AdminOrders_Ship", StaffActionRules.Key("AdminOrders", "Ship"));
    }

    [Fact]
    public async Task The_order_page_shows_who_did_what_with_it()
    {
        using (var scope = _services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            await users.CreateAsync(new ApplicationUser { Id = "u-packer", UserName = "ania@example.test", Email = "ania@example.test", FirstName = "Ania", LastName = "Nowak" });
        }

        var recorder = new StaffActionRecorder(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<StaffActionRecorder>.Instance);
        var (before, after) = Press(typeof(AdminOrdersController), "Ship", Packer, new RedirectToActionResult("Details", null, null),
            arguments: new[] { ("id", (object?)5) });
        await recorder.OnActionExecutionAsync(before, () => Task.FromResult(after));

        // Another order's button stays on that order
        var (other, otherAfter) = Press(typeof(AdminOrdersController), "Tracking", Packer, new RedirectToActionResult("Details", null, null),
            arguments: new[] { ("id", (object?)6) });
        await recorder.OnActionExecutionAsync(other, () => Task.FromResult(otherAfter));

        using var read = _services.CreateScope();
        var rows = await read.ServiceProvider.GetRequiredService<IStaffActivity>().OnAsync("AdminOrders", "5", StaffActionRules.OnOrder);
        var row = Assert.Single(rows);
        Assert.Equal(("Ania Nowak", "Activity_AdminOrders_Ship"), (row.Who, row.Key));

        var (page, more) = await read.ServiceProvider.GetRequiredService<IStaffActivity>().PageAsync("u-packer", 1);
        Assert.Equal(2, page.Count);
        Assert.False(more);
    }
}
