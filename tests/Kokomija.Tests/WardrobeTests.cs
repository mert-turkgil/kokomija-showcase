using System.Reflection;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Layout;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kokomija.Tests;

/// <summary>
/// The home page wardrobes: what may hang in them (at least one known 3D object, at most three, in the shop's colours, briefs by
/// default), the owner's choice kept and read back, and a request for a new object reaching the developer even when its e-mail
/// fails.
/// </summary>
public sealed class WardrobeTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CatalogueCache _catalogue = new(new MemoryCache(new MemoryCacheOptions()));

    public WardrobeTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(new CatalogueChangeInterceptor(_catalogue)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        _unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    // ---------- What may hang ----------

    [Fact]
    public void A_wardrobe_nobody_set_holds_briefs_a_different_colour_in_each()
    {
        Assert.Equal([new WardrobeItem("briefs", "terracotta")], WardrobeItems.Default(0));
        Assert.Equal([new WardrobeItem("briefs", "linen")], WardrobeItems.Default(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("[{\"kind\":\"rocket\",\"colour\":\"navy\"}]")]
    [InlineData("[{\"kind\":\"socks\",\"colour\":\"gold\"}]")]
    public void Anything_unreadable_or_unknown_falls_back_to_the_default(string? stored) =>
        Assert.Equal(WardrobeItems.Default(0), WardrobeItems.Parse(stored, 0));

    [Fact]
    public void Unknown_objects_are_dropped_and_no_more_than_three_kept()
    {
        var items = WardrobeItems.Clean(
        [
            new("socks", "navy"), new("rocket", "navy"), null, new("bra", "amber"), new("towel", "sage"), new("tee", "linen"),
        ]);
        Assert.NotNull(items);
        Assert.Equal(["socks", "bra", "towel"], items.Select(i => i.Kind));
        Assert.Null(WardrobeItems.Clean([null, new("rocket", "navy")]));
    }

    [Fact]
    public void Every_object_on_offer_has_a_silhouette_and_the_scene_gets_colour_tokens()
    {
        Assert.All(WardrobeItems.Kinds, kind => Assert.True(WardrobeShapes.All.ContainsKey(kind), kind));
        Assert.Equal("[[\"bra\",\"--kk-amber-400\"]]", WardrobeItems.ForScene([new("bra", "amber")]));
        var stored = WardrobeItems.Serialize([new("socks", "sage")]);
        Assert.Equal([new WardrobeItem("socks", "sage")], WardrobeItems.Parse(stored, 1));
    }

    // ---------- The owner's choice ----------

    [Fact]
    public async Task What_the_owner_hangs_is_kept_per_wardrobe_and_shows_at_once()
    {
        var doors = new HomeDoorsService(_unitOfWork, Navigation(), _catalogue);
        Assert.Equal([WardrobeItems.Default(0), WardrobeItems.Default(1)], await doors.ItemsAsync());

        Assert.True(await doors.SaveItemsAsync(1, [new("socks", "navy"), null, new("towel", "linen")]));
        var after = await doors.ItemsAsync();
        Assert.Equal(WardrobeItems.Default(0), after[0]);
        Assert.Equal([new WardrobeItem("socks", "navy"), new WardrobeItem("towel", "linen")], after[1]);

        // Saved again: one row per wardrobe, updated
        Assert.True(await doors.SaveItemsAsync(1, [new("bra", "amber")]));
        Assert.Equal([new WardrobeItem("bra", "amber")], (await doors.ItemsAsync())[1]);
        Assert.Equal(1, await _db.SiteSettings.CountAsync(s => s.Key == "Home.Door2Items"));
    }

    [Fact]
    public async Task An_empty_choice_or_a_third_wardrobe_saves_nothing()
    {
        var doors = new HomeDoorsService(_unitOfWork, Navigation(), _catalogue);
        Assert.False(await doors.SaveItemsAsync(0, [null, null]));
        Assert.False(await doors.SaveItemsAsync(2, [new("socks", "navy")]));
        Assert.False(await _db.SiteSettings.AnyAsync());
    }

    // ---------- A new object: a request to the developer ----------

    [Fact]
    public async Task A_request_is_saved_and_e_mailed_to_the_developer()
    {
        var email = DispatchProxy.Create<IEmailService, FakeEmail>();
        var requests = Requests(email);

        var request = await requests.CreateAsync(DeveloperRequestTopics.WardrobeObject, "  Piżama w paski\ndługa  ", "u1", "anna@kokomija.test");

        Assert.NotNull(request);
        Assert.Equal("Piżama w paski\ndługa", request.Details);
        var sent = Assert.Single(((FakeEmail)(object)email).Sent);
        Assert.Equal("dev@kokomija.test", sent.To);
        Assert.Equal(EmailKinds.Developer, sent.Kind);
        Assert.Contains("Piżama w paski", sent.Body);
        Assert.Contains("/AdminDeveloper/Requests", sent.Body);
        Assert.Equal(1, await requests.WaitingCountAsync());
    }

    [Fact]
    public async Task A_failed_e_mail_never_loses_the_request()
    {
        var email = DispatchProxy.Create<IEmailService, FakeEmail>();
        ((FakeEmail)(object)email).Fail = true;

        var request = await Requests(email).CreateAsync(DeveloperRequestTopics.WardrobeObject, "Szlafrok", null, "anna");

        Assert.NotNull(request);
        Assert.Equal(1, await _db.DeveloperRequests.CountAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Empty_or_too_long_words_save_nothing(string? details)
    {
        var requests = Requests(DispatchProxy.Create<IEmailService, FakeEmail>());
        Assert.Null(await requests.CreateAsync(DeveloperRequestTopics.WardrobeObject, details, null, "anna"));
        Assert.Null(await requests.CreateAsync(DeveloperRequestTopics.WardrobeObject, new string('x', IDeveloperRequestService.MaxLength + 1), null, "anna"));
        Assert.False(await _db.DeveloperRequests.AnyAsync());
    }

    [Fact]
    public async Task Waiting_requests_come_first_and_done_once()
    {
        var requests = Requests(DispatchProxy.Create<IEmailService, FakeEmail>());
        var first = await requests.CreateAsync(DeveloperRequestTopics.WardrobeObject, "Piżama", null, "anna");
        var second = await requests.CreateAsync(DeveloperRequestTopics.WardrobeObject, "Szlafrok", null, "anna");

        Assert.True(await requests.MarkDoneAsync(second!.Id));
        Assert.False(await requests.MarkDoneAsync(second.Id));
        Assert.False(await requests.MarkDoneAsync(999));

        var list = await requests.ListAsync();
        Assert.Equal([first!.Id, second.Id], list.Select(r => r.Id));
        Assert.Equal(1, await requests.WaitingCountAsync());
    }

    private DeveloperRequestService Requests(IEmailService email) => new(_unitOfWork, email,
        DispatchProxy.Create<IEmailTemplateService, FakeTemplates>(), DispatchProxy.Create<ILocalizationService, FakeWords>(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Developer:Email"] = "dev@kokomija.test",
            ["AppSettings:BaseUrl"] = "https://kokomija.test",
        }).Build(),
        NullLogger<DeveloperRequestService>.Instance);

    private static IStorefrontNavigationService Navigation()
    {
        var navigation = DispatchProxy.Create<IStorefrontNavigationService, FakeNavigation>();
        return navigation;
    }

    public record Mail(string To, string Subject, string Body, string? Kind);

    public class FakeEmail : DispatchProxy
    {
        public List<Mail> Sent { get; } = new();
        public bool Fail { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IEmailService.SendEmailAsync) || args?.Length != 6)
                throw new NotSupportedException(method?.Name);
            if (Fail) throw new InvalidOperationException("The mail server is away");
            Sent.Add(new Mail((string)args[0]!, (string)args[1]!, (string)args[2]!, (string?)args[4]));
            return Task.CompletedTask;
        }
    }

    public class FakeTemplates : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            Task.FromResult("{{TITLE}}|{{INTRO}}|{{BLOCKS}}|{{BUTTON}}|{{REASON}}");
    }

    public class FakeWords : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => args?[0] as string;
    }

    public class FakeNavigation : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Task.FromResult<IReadOnlyList<NavCategoryViewModel>>(
        [
            new NavCategoryViewModel { Id = 1, Name = "Damskie", Slug = "damskie" },
            new NavCategoryViewModel { Id = 2, Name = "Męskie", Slug = "meskie" },
        ]);
    }
}
