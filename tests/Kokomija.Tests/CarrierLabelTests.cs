using System.Net;
using System.Text;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Kokomija.Services.Carriers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// A paid order gets its label by itself; whatever goes wrong ends in "by hand" with a reason, and a shipment is never
/// asked for twice by itself. No test here talks to a real carrier.
/// </summary>
public class CarrierLabelTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly FakeCarrier _carrier = new();
    private readonly FakeNotifier _notifier = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "kk-labels-" + Guid.NewGuid().ToString("N"));

    public CarrierLabelTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        _unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());

        _db.ShippingProviders.Add(new ShippingProvider { Id = 1, Name = "Fake Kurier", Code = "fake", TrackingUrlTemplate = "https://track.example/{trackingNumber}" });
        _db.ShippingProviders.Add(new ShippingProvider { Id = 2, Name = "Poczta", Code = "poczta_polska" });
        _db.ShippingRates.Add(new ShippingRate { Id = 10, ShippingProviderId = 1, Name = "Kurier", BasePrice = 15m });
        _db.ShippingRates.Add(new ShippingRate { Id = 20, ShippingProviderId = 2, Name = "Poczta", BasePrice = 12m });
        // InPost with real keys in its row, as the shop's database has them
        _db.ShippingProviders.Add(new ShippingProvider { Id = 3, Name = "InPost Kurier", Code = "inpost_courier", ApiKey = "real-token", ApiAccountNumber = "real-org", ApiBaseUrl = CarrierAccess.InPostUrl });
        _db.ShippingRates.Add(new ShippingRate { Id = 30, ShippingProviderId = 3, Name = "InPost Kurier", BasePrice = 16m });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private ShipmentLabelService Service(bool on = true, Dictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?>(settings ?? new()) { ["Shipping:AutoLabels"] = on ? "true" : "false" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(all).Build();
        return new(_unitOfWork, new ICarrierLabelProvider[] { _carrier }, new CarrierAccess(configuration), _notifier,
            configuration, new FakeEnvironment(_root), NullLogger<ShipmentLabelService>.Instance);
    }

    private Order PaidOrder(int id = 1, int rateId = 10, string status = "processing")
    {
        var order = new Order
        {
            Id = id, OrderNumber = "ORD-" + id, StripePaymentIntentId = "pi_" + id, TotalAmount = 100m, ShippingCost = 15m,
            OrderStatus = status, PaymentStatus = "paid", CustomerEmail = "anna@example.com", CustomerName = "Anna Nowak",
            CustomerPhone = "+48 600 100 200", ShippingAddress = "ul. Polna 4a/7", ShippingCity = "Kraków", ShippingPostalCode = "30-001",
            ShippingCountry = "PL", ShippingRateId = rateId, CreatedAt = DateTime.UtcNow
        };
        _db.Orders.Add(order);
        _db.SaveChanges();
        return order;
    }

    private OrderShipment Shipment(int orderId = 1) => _db.OrderShipments.Single(s => s.OrderId == orderId);

    /// <summary>Makes the next round ask the carrier where the parcel is, as if half an hour had passed.</summary>
    private void LetTimePass(int orderId = 1)
    {
        var shipment = Shipment(orderId);
        shipment.UpdatedAt = DateTime.UtcNow.AddHours(-1);
        _db.SaveChanges();
    }

    [Fact]
    public async Task Switched_off_nothing_is_asked_and_nothing_changes()
    {
        PaidOrder();
        var round = await Service(on: false).RunAsync();

        Assert.Equal(new LabelRound(0, 0, 0, 0), round);
        Assert.Empty(_db.OrderShipments);
        Assert.Equal(0, _carrier.Created);
    }

    [Fact]
    public async Task A_paid_order_gets_its_number_and_label_and_the_file_can_be_printed()
    {
        PaidOrder();
        var service = Service();

        await service.RunAsync();   // asks; the same round collects the number and the label
        var shipment = Shipment();

        Assert.Equal(LabelState.Ready, shipment.LabelState);
        Assert.Equal("SHIP-1", shipment.CarrierShipmentId);
        Assert.Equal("TRACK-1", shipment.TrackingNumber);
        Assert.Equal(1, _carrier.Created);
        Assert.Equal("ORD-1", _carrier.LastParcel!.Reference);
        Assert.Equal("%PDF-fake", Encoding.ASCII.GetString((await service.ReadLabelAsync(1))!));
        // The order hasn't left: a label is not a parcel in the carrier's hands
        Assert.Equal("processing", _db.Orders.Single().OrderStatus);
        Assert.Empty(_notifier.Shipped);
    }

    [Fact]
    public async Task Rounds_never_ask_for_a_second_shipment()
    {
        PaidOrder();
        var service = Service();
        for (var i = 0; i < 5; i++) await service.RunAsync();

        Assert.Equal(1, _carrier.Created);
        Assert.Single(_db.OrderShipments);
    }

    // ---------- Real or test labels: the carrier's system follows the payments (CarrierAccess) ----------

    [Fact]
    public async Task Test_payments_without_test_keys_make_inpost_labels_by_hand_and_ask_nobody()
    {
        PaidOrder(rateId: 30);   // the row holds real keys; test payments never use them
        await Service().RunAsync();

        Assert.Equal(LabelState.Manual, Shipment().LabelState);
        Assert.Equal(LabelWhy.NoTestKeys, Shipment().LabelNote);
        Assert.Equal(0, _carrier.Created);
    }

    [Fact]
    public async Task Test_payments_ask_inpost_s_test_system_with_the_test_keys()
    {
        PaidOrder(rateId: 30);
        await Service(settings: new() { ["InPost:Sandbox:ShipXApiToken"] = "test-token", ["InPost:Sandbox:OrganizationId"] = "test-org" }).RunAsync();

        Assert.Equal(1, _carrier.Created);
        Assert.Equal((CarrierAccess.InPostSandboxUrl, "test-token", "test-org"),
            (_carrier.LastCarrier!.ApiBaseUrl, _carrier.LastCarrier.ApiKey, _carrier.LastCarrier.ApiAccountNumber));
        Assert.Equal(LabelState.Ready, Shipment().LabelState);
    }

    [Fact]
    public async Task Real_payments_ask_inpost_s_real_system()
    {
        PaidOrder(rateId: 30);
        await Service(settings: new() { ["Stripe:SecretKey"] = "sk_live_1", ["InPost:OrganizationId"] = "org-from-settings" }).RunAsync();

        Assert.Equal(1, _carrier.Created);
        Assert.Equal((CarrierAccess.InPostUrl, "real-token", "org-from-settings"),
            (_carrier.LastCarrier!.ApiBaseUrl, _carrier.LastCarrier.ApiKey, _carrier.LastCarrier.ApiAccountNumber));
    }

    [Fact]
    public void The_carriers_system_follows_the_payments()
    {
        var row = new ShippingProvider { Id = 3, Name = "InPost", Code = "inpost_paczkomat", ApiKey = "real-token", ApiAccountNumber = "real-org" };
        CarrierLink Link(Dictionary<string, string?> settings) =>
            new CarrierAccess(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).For(row);

        // Test payments: never the row's real keys
        Assert.Equal(new CarrierLink(CarrierSystem.Test, CarrierKeys.TestMissing, null), Link(new()));
        Assert.Equal(new CarrierLink(CarrierSystem.Test, CarrierKeys.TestMissing, null),
            Link(new() { ["Stripe:SecretKey"] = "sk_test_1", ["InPost:ShipXApiToken"] = "real-token-2", ["InPost:OrganizationId"] = "real-org-2" }));
        var test = Link(new() { ["InPost:Sandbox:ShipXApiToken"] = "t", ["InPost:Sandbox:OrganizationId"] = "o", ["InPost:Sandbox:BaseUrl"] = "https://sandbox.example/" });
        Assert.Equal((CarrierSystem.Test, CarrierKeys.Ready, "t", "o", "https://sandbox.example/"),
            (test.System, test.Keys, test.Carrier!.ApiKey, test.Carrier.ApiAccountNumber, test.Carrier.ApiBaseUrl));

        // Real payments: the settings first, an empty setting falls back to the row
        var real = Link(new() { ["Stripe:SecretKey"] = "rk_live_1", ["InPost:ShipXApiToken"] = "", ["InPost:OrganizationId"] = "  " });
        Assert.Equal((CarrierSystem.Real, "real-token", "real-org", CarrierAccess.InPostUrl), (real.System, real.Carrier!.ApiKey, real.Carrier.ApiAccountNumber, real.Carrier.ApiBaseUrl));
        Assert.False(real.Carrier.UseSandbox);
        Assert.NotSame(row, real.Carrier);   // a copy: the row in the database is never changed

        // Real payments without an organisation id: by hand
        row.ApiAccountNumber = null;
        Assert.Equal(new CarrierLink(CarrierSystem.Real, CarrierKeys.Missing, null), Link(new() { ["Stripe:SecretKey"] = "sk_live_1" }));

        // A carrier the shop has no settings for is passed as its row says
        var other = new ShippingProvider { Code = "fake" };
        Assert.Same(other, new CarrierAccess(new ConfigurationBuilder().Build()).For(other).Carrier);
    }

    [Fact]
    public async Task A_carrier_with_no_plug_in_is_made_by_hand()
    {
        PaidOrder(rateId: 20);
        await Service().RunAsync();

        Assert.Equal(LabelState.Manual, Shipment().LabelState);
        Assert.Equal(LabelWhy.NoPlugin, Shipment().LabelNote);
        Assert.Equal(0, _carrier.Created);
    }

    [Fact]
    public async Task A_carrier_that_is_down_is_tried_three_times_then_made_by_hand()
    {
        PaidOrder();
        _carrier.Create = _ => new CarrierAnswer(CarrierOutcome.Down, Why: LabelWhy.CarrierDown);
        var service = Service();

        await service.RunAsync();
        Assert.Equal(LabelState.None, Shipment().LabelState);
        await service.RunAsync();
        Assert.Equal(LabelState.None, Shipment().LabelState);
        await service.RunAsync();

        Assert.Equal(LabelState.Manual, Shipment().LabelState);
        Assert.Equal(LabelWhy.CarrierDown, Shipment().LabelNote);
        Assert.Equal(3, _carrier.Created);

        await service.RunAsync();
        Assert.Equal(3, _carrier.Created);
    }

    [Fact]
    public async Task A_carrier_that_comes_back_on_the_second_try_gives_the_label()
    {
        PaidOrder();
        var calls = 0;
        _carrier.Create = _ => ++calls == 1 ? new CarrierAnswer(CarrierOutcome.Down, Why: LabelWhy.CarrierDown) : new CarrierAnswer(CarrierOutcome.Accepted, "SHIP-1");
        var service = Service();

        await service.RunAsync();
        await service.RunAsync();

        Assert.Equal(LabelState.Ready, Shipment().LabelState);
    }

    [Theory]
    [InlineData(CarrierOutcome.Refused, LabelWhy.NoPhone)]
    [InlineData(CarrierOutcome.Unsure, LabelWhy.CarrierUnsure)]
    public async Task A_refusal_or_an_unclear_answer_is_never_tried_again(CarrierOutcome outcome, string why)
    {
        PaidOrder();
        _carrier.Create = _ => new CarrierAnswer(outcome, Why: why);
        var service = Service();

        await service.RunAsync();
        await service.RunAsync();

        Assert.Equal(LabelState.Manual, Shipment().LabelState);
        Assert.Equal(why, Shipment().LabelNote);
        Assert.Equal(1, _carrier.Created);
    }

    [Fact]
    public async Task A_shipment_that_never_gets_a_number_falls_to_by_hand_after_half_an_hour()
    {
        PaidOrder();
        _carrier.Read = id => new CarrierAnswer(CarrierOutcome.Accepted, id);
        var service = Service();

        await service.RunAsync();
        Assert.Equal(LabelState.Requested, Shipment().LabelState);

        var shipment = Shipment();
        shipment.LabelRequestedAt = DateTime.UtcNow.AddMinutes(-31);
        _db.SaveChanges();
        await service.RunAsync();

        Assert.Equal(LabelState.Manual, Shipment().LabelState);
        Assert.Equal(LabelWhy.CarrierSlow, Shipment().LabelNote);
    }

    [Fact]
    public async Task The_order_follows_the_parcel_shipped_with_one_email_then_delivered()
    {
        PaidOrder();
        var service = Service();
        await service.RunAsync();

        _carrier.Progress = CarrierProgress.LabelOnly;
        LetTimePass();
        await service.RunAsync();
        Assert.Equal("processing", _db.Orders.Single().OrderStatus);

        _carrier.Progress = CarrierProgress.OnTheWay;
        LetTimePass();
        await service.RunAsync();
        Assert.Equal("shipped", _db.Orders.Single().OrderStatus);
        Assert.NotNull(_db.Orders.Single().ShippedAt);
        Assert.Equal(("Fake Kurier", "TRACK-1", "https://track.example/TRACK-1"), Assert.Single(_notifier.Shipped));

        LetTimePass();
        await service.RunAsync();   // still on the way: no second e-mail
        Assert.Single(_notifier.Shipped);

        _carrier.Progress = CarrierProgress.Delivered;
        LetTimePass();
        await service.RunAsync();
        Assert.Equal("delivered", _db.Orders.Single().OrderStatus);
        Assert.NotNull(_db.Orders.Single().DeliveredAt);
        Assert.Equal(ShipmentStatus.Delivered, Shipment().Status);
    }

    [Fact]
    public async Task A_cancelled_order_is_left_alone_whatever_the_carrier_says()
    {
        var order = PaidOrder();
        var service = Service();
        await service.RunAsync();

        order.OrderStatus = "cancelled";
        _db.SaveChanges();
        _carrier.Progress = CarrierProgress.Delivered;
        LetTimePass();
        await service.RunAsync();

        Assert.Equal("cancelled", _db.Orders.Single().OrderStatus);
        Assert.Empty(_notifier.Shipped);
    }

    [Fact]
    public async Task Staff_can_ask_again_for_a_label_made_by_hand()
    {
        PaidOrder();
        _carrier.Create = _ => new CarrierAnswer(CarrierOutcome.Refused, Why: LabelWhy.CarrierRefused);
        var service = Service();
        await service.RunAsync();
        Assert.Equal(LabelState.Manual, Shipment().LabelState);

        _carrier.Create = null;
        Assert.Equal(LabelAsk.Asked, await service.RequestAsync(1));
        await service.RunAsync();

        Assert.Equal(LabelState.Ready, Shipment().LabelState);
        Assert.Equal(LabelAsk.AlreadyAsked, await service.RequestAsync(1));   // a second label would cost money
        Assert.Equal(2, _carrier.Created);
    }

    // ---------- the mode staff choose (Przewoźnicy) ----------

    [Fact]
    public async Task With_the_button_nothing_is_asked_until_staff_press_it()
    {
        var service = Service(on: false);
        await service.SetModeAsync(LabelMode.Button);
        PaidOrder();

        await service.RunAsync();
        Assert.Equal(0, _carrier.Created);
        Assert.Empty(_db.OrderShipments);

        Assert.Equal(LabelAsk.Asked, await service.RequestAsync(1));
        await service.RunAsync();   // the round still collects the number and the label

        Assert.Equal(1, _carrier.Created);
        Assert.Equal(LabelState.Ready, Shipment().LabelState);
        Assert.Equal("TRACK-1", Shipment().TrackingNumber);
    }

    [Fact]
    public async Task Switched_off_the_button_asks_nothing()
    {
        PaidOrder();
        Assert.Equal(LabelAsk.Off, await Service(on: false).RequestAsync(1));
        Assert.Equal(0, _carrier.Created);
        Assert.Empty(_db.OrderShipments);
    }

    [Fact]
    public async Task The_button_never_asks_for_a_parcel_already_sent_by_hand_or_an_order_that_left()
    {
        var service = Service(on: false);
        await service.SetModeAsync(LabelMode.Button);
        PaidOrder(1);
        _db.OrderShipments.Add(new OrderShipment { OrderId = 1, ShippingProviderId = 1, TrackingNumber = "TYPED-1", CreatedAt = DateTime.UtcNow });
        PaidOrder(2, status: "shipped");
        PaidOrder(3, status: "cancelled");

        Assert.Equal(LabelAsk.AlreadyAsked, await service.RequestAsync(1));
        Assert.Equal(LabelAsk.NotPossible, await service.RequestAsync(2));
        Assert.Equal(LabelAsk.NotPossible, await service.RequestAsync(3));
        Assert.Equal(LabelAsk.NotPossible, await service.RequestAsync(99));
        Assert.Equal(0, _carrier.Created);
    }

    [Fact]
    public async Task Automatic_reaches_only_orders_paid_after_it_was_switched_on()
    {
        var packedByHand = PaidOrder(1);
        packedByHand.CreatedAt = DateTime.UtcNow.AddMinutes(-20);
        _db.SaveChanges();

        var service = Service(on: false);
        await service.SetModeAsync(LabelMode.Automatic);
        var paidLater = PaidOrder(2);
        paidLater.CreatedAt = DateTime.UtcNow.AddSeconds(1);
        _db.SaveChanges();

        await service.RunAsync();

        Assert.Equal(1, _carrier.Created);
        Assert.Equal("ORD-2", _carrier.LastParcel!.Reference);
        Assert.Equal(LabelState.Ready, Shipment(2).LabelState);
        Assert.Empty(_db.OrderShipments.Where(s => s.OrderId == 1));
        // The older one can still get its label with the button
        Assert.Equal(LabelAsk.Asked, await service.RequestAsync(1));
    }

    [Fact]
    public async Task The_mode_staff_saved_wins_over_the_old_setting_and_keeps_its_date()
    {
        var service = Service(on: true);
        Assert.Equal(LabelMode.Automatic, await service.ModeAsync());   // until staff choose, the old switch decides

        await service.SetModeAsync(LabelMode.Off, "anna");
        Assert.Equal(LabelMode.Off, await service.ModeAsync());
        PaidOrder();
        Assert.Equal(new LabelRound(0, 0, 0, 0), await service.RunAsync());

        var row = _db.SiteSettings.Single(s => s.Key == ShipmentLabelService.ModeKey);
        row.UpdatedAt = DateTime.UtcNow.AddDays(-1);
        _db.SaveChanges();
        await service.SetModeAsync(LabelMode.Off, "piotr");   // the same choice again: nothing moves
        Assert.True(_db.SiteSettings.Single(s => s.Key == ShipmentLabelService.ModeKey).UpdatedAt < DateTime.UtcNow.AddHours(-1));
        Assert.Equal("anna", _db.SiteSettings.Single(s => s.Key == ShipmentLabelService.ModeKey).UpdatedBy);
    }

    [Fact]
    public async Task Old_orders_and_orders_that_already_left_get_no_label()
    {
        var old = PaidOrder(1);
        old.CreatedAt = DateTime.UtcNow.AddDays(-10);
        PaidOrder(2, status: "shipped");
        PaidOrder(3, status: "cancelled");
        _db.SaveChanges();

        await Service().RunAsync();

        Assert.Equal(0, _carrier.Created);
        Assert.Empty(_db.OrderShipments);
    }

    // ---------- InPost's own rules ----------

    [Theory]
    [InlineData("+48 600 100 200", "600100200")]
    [InlineData("600-100-200", "600100200")]
    [InlineData("0048600100200", "600100200")]
    [InlineData("12 345 67 89", "123456789")]
    [InlineData("+49 151 1234567", null)]
    [InlineData("60010020", null)]
    [InlineData(null, null)]
    public void A_phone_is_nine_polish_digits_or_nothing(string? typed, string? expected) => Assert.Equal(expected, InPostLabelProvider.Phone(typed));

    [Theory]
    [InlineData("ul. Polna 4a/7", "ul. Polna", "4a/7")]
    [InlineData("Długa 12", "Długa", "12")]
    [InlineData("al. 3 Maja 5", "al. 3 Maja", "5")]
    [InlineData("Rynek Główny 3 - 5", "Rynek Główny", "3-5")]
    [InlineData("os. Tysiąclecia 14 / 2", "os. Tysiąclecia", "14/2")]
    public void An_address_line_is_split_into_street_and_building(string line, string street, string building) =>
        Assert.Equal((street, building), InPostLabelProvider.Split(line));

    [Theory]
    [InlineData("Paczkomat KRA010")]
    [InlineData("Polna")]
    [InlineData("12")]
    [InlineData("")]
    [InlineData(null)]
    public void A_line_without_a_building_number_is_not_guessed(string? line) => Assert.Null(InPostLabelProvider.Split(line));

    [Theory]
    [InlineData("confirmed", CarrierProgress.LabelOnly)]
    [InlineData("collected_from_sender", CarrierProgress.OnTheWay)]
    [InlineData("ready_to_pickup", CarrierProgress.OnTheWay)]
    [InlineData("delivered", CarrierProgress.Delivered)]
    [InlineData("something_new", CarrierProgress.Unknown)]
    [InlineData(null, CarrierProgress.Unknown)]
    public void InPost_statuses_become_the_three_steps(string? status, CarrierProgress expected) => Assert.Equal(expected, InPostLabelProvider.Progress(status));

    [Fact]
    public async Task InPost_courier_is_asked_with_the_split_address_and_the_token()
    {
        var http = new FakeHttp((request, _) => new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{\"id\": 987, \"status\": \"created\", \"tracking_number\": null}") });
        var answer = await InPost(http).CreateAsync(Carrier("inpost_courier"), Parcel(), default);

        Assert.Equal(CarrierOutcome.Accepted, answer.Outcome);
        Assert.Equal("987", answer.ShipmentId);
        Assert.Equal("https://sandbox.example/v1/organizations/org-1/shipments", http.Requests.Single().Url);
        Assert.Equal("Bearer test-token", http.Requests.Single().Authorization);
        var body = http.Requests.Single().Body;
        Assert.Contains("\"street\":\"ul. Polna\"", body);
        Assert.Contains("\"building_number\":\"4a/7\"", body);
        Assert.Contains("\"phone\":\"600100200\"", body);
        Assert.Contains("\"first_name\":\"Anna\"", body);
        Assert.Contains("\"service\":\"inpost_courier_standard\"", body);
        Assert.Contains("\"reference\":\"ORD-1\"", body);
    }

    [Fact]
    public async Task InPost_is_not_called_when_the_parcel_cannot_be_described()
    {
        var http = new FakeHttp((_, _) => throw new InvalidOperationException("no call expected"));
        var inpost = InPost(http);

        Assert.Equal(LabelWhy.NoLocker, (await inpost.CreateAsync(Carrier("inpost_paczkomat"), Parcel(), default)).Why);
        Assert.Equal(LabelWhy.NoPhone, (await inpost.CreateAsync(Carrier("inpost_courier"), Parcel() with { Phone = "123" }, default)).Why);
        Assert.Equal(LabelWhy.Address, (await inpost.CreateAsync(Carrier("inpost_courier"), Parcel() with { AddressLine = "Polna" }, default)).Why);
        Assert.Equal(LabelWhy.Address, (await inpost.CreateAsync(Carrier("inpost_courier"), Parcel() with { Name = "Anna" }, default)).Why);
        var noAccess = Carrier("inpost_courier");
        noAccess.ApiAccountNumber = null;
        Assert.Equal(LabelWhy.NotSetUp, (await inpost.CreateAsync(noAccess, Parcel(), default)).Why);
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, CarrierOutcome.Refused, LabelWhy.CarrierRefused)]
    [InlineData(HttpStatusCode.Unauthorized, CarrierOutcome.Refused, LabelWhy.NotSetUp)]
    [InlineData(HttpStatusCode.TooManyRequests, CarrierOutcome.Down, LabelWhy.CarrierDown)]
    [InlineData(HttpStatusCode.BadGateway, CarrierOutcome.Down, LabelWhy.CarrierDown)]
    public async Task InPost_errors_say_whether_trying_again_can_help(HttpStatusCode status, CarrierOutcome outcome, string why)
    {
        var http = new FakeHttp((_, _) => new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"x\"}") });
        var answer = await InPost(http).CreateAsync(Carrier("inpost_courier"), Parcel(), default);

        Assert.Equal(outcome, answer.Outcome);
        Assert.Equal(why, answer.Why);
    }

    [Fact]
    public async Task InPost_cut_off_mid_call_is_unsure_and_no_connection_is_down()
    {
        var cut = new FakeHttp((_, _) => throw new TaskCanceledException("timeout"));
        Assert.Equal(CarrierOutcome.Unsure, (await InPost(cut).CreateAsync(Carrier("inpost_courier"), Parcel(), default)).Outcome);

        var offline = new FakeHttp((_, _) => throw new HttpRequestException("no route"));
        Assert.Equal(CarrierOutcome.Down, (await InPost(offline).CreateAsync(Carrier("inpost_courier"), Parcel(), default)).Outcome);
    }

    [Fact]
    public async Task InPost_gives_the_label_only_once_the_shipment_has_a_number()
    {
        var number = (string?)null;
        var http = new FakeHttp((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/label", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4")) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(number == null ? "{\"id\":987,\"tracking_number\":null}" : "{\"id\":987,\"tracking_number\":\"" + number + "\"}") });
        var inpost = InPost(http);

        var waiting = await inpost.ReadAsync(Carrier("inpost_courier"), "987", default);
        Assert.Null(waiting.TrackingNumber);
        Assert.Null(waiting.Label);

        number = "600000000000000000000001";
        var ready = await inpost.ReadAsync(Carrier("inpost_courier"), "987", default);
        Assert.Equal(number, ready.TrackingNumber);
        Assert.Equal("%PDF-1.4", Encoding.ASCII.GetString(ready.Label!));
    }

    private static InPostLabelProvider InPost(FakeHttp http) =>
        new(http, new ConfigurationBuilder().Build(), NullLogger<InPostLabelProvider>.Instance);

    private static ShippingProvider Carrier(string code) => new()
    {
        Id = 5, Name = "InPost", Code = code, ApiKey = "test-token", ApiAccountNumber = "org-1",
        UseSandbox = true, SandboxApiBaseUrl = "https://sandbox.example/", ApiBaseUrl = "https://never-called.example"
    };

    private static ParcelRequest Parcel() =>
        new("ORD-1", "Anna Nowak", "anna@example.com", "+48 600 100 200", "ul. Polna 4a/7", "Kraków", "30-001", "PL", null);

    // ---------- fakes ----------

    private sealed class FakeCarrier : ICarrierLabelProvider
    {
        public int Created;
        public ParcelRequest? LastParcel;
        public Func<ParcelRequest, CarrierAnswer>? Create;
        public Func<string, CarrierAnswer>? Read;
        public CarrierProgress Progress = CarrierProgress.LabelOnly;

        public ShippingProvider? LastCarrier;

        public bool Handles(string carrierCode) => carrierCode is "fake" or "inpost_courier";

        public Task<CarrierAnswer> CreateAsync(ShippingProvider carrier, ParcelRequest parcel, CancellationToken cancellation)
        {
            Created++;
            LastParcel = parcel;
            LastCarrier = carrier;
            return Task.FromResult(Create?.Invoke(parcel) ?? new CarrierAnswer(CarrierOutcome.Accepted, "SHIP-1"));
        }

        public Task<CarrierAnswer> ReadAsync(ShippingProvider carrier, string carrierShipmentId, CancellationToken cancellation) =>
            Task.FromResult(Read?.Invoke(carrierShipmentId)
                ?? new CarrierAnswer(CarrierOutcome.Accepted, carrierShipmentId, "TRACK-1", Encoding.ASCII.GetBytes("%PDF-fake")));

        public Task<CarrierProgress> TrackAsync(ShippingProvider carrier, string trackingNumber, CancellationToken cancellation) => Task.FromResult(Progress);
    }

    private sealed class FakeNotifier : IOrderNotifier
    {
        public List<(string Carrier, string? Number, string? Url)> Shipped { get; } = new();

        public Task ShippedAsync(Order order, string carrier, string? trackingNumber, string? trackingUrl)
        {
            Shipped.Add((carrier, trackingNumber, trackingUrl));
            return Task.CompletedTask;
        }

        public Task CancelledAsync(Order order) => Task.CompletedTask;
        public Task ReturnReceivedAsync(Order order, IReadOnlyList<string> items, DateTime requestedAtUtc, string? returnsTo) => Task.CompletedTask;
        public Task ReturnUnderWayAsync(Order order, DateTime requestedAtUtc) => Task.CompletedTask;
        public Task ReturnRefundedAsync(Order order, string item, decimal amount, string? message) => Task.CompletedTask;
        public Task ReturnRefusedAsync(Order order, string item, string? message) => Task.CompletedTask;
        public Task RefundedAsync(Order order, decimal amount, decimal refundedTotal) => Task.CompletedTask;
    }

    private sealed class FakeEnvironment : IHostEnvironment
    {
        public FakeEnvironment(string root) => ContentRootPath = root;
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Kokomija.Tests";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>An HTTP client whose every request is answered here, and recorded. Nothing leaves the machine.</summary>
    private sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _answer;
        public List<(string Url, string? Authorization, string Body)> Requests { get; } = new();

        public FakeHttp(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> answer) => _answer = answer;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var response = _answer(request, cancellationToken);
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            return response;
        }
    }
}
