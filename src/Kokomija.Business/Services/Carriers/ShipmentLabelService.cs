using Microsoft.Extensions.Hosting;
using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services.Carriers
{
    /// <summary>
    /// How the shop gets carrier labels, chosen by staff in Przewoźnicy (<see cref="IShipmentLabelService.SetModeAsync"/>).
    /// Off: staff type the tracking number, as before. Button: each order has "Zamów etykietę", and the shop asks the carrier
    /// when staff press it. Automatic: the shop asks by itself as soon as an order is paid.
    /// </summary>
    public enum LabelMode { Off, Button, Automatic }

    /// <summary>What pressing "Zamów etykietę" did.</summary>
    public enum LabelAsk
    {
        /// <summary>Labels are switched off.</summary>
        Off,
        /// <summary>The order isn't paid and waiting to leave, or has no delivery choice.</summary>
        NotPossible,
        /// <summary>A label was already asked for or made, or the parcel already left: a second one would cost money.</summary>
        AlreadyAsked,
        /// <summary>Asked: the shipment's state says how it went (ready, waiting for the number, or by hand with the reason).</summary>
        Asked,
    }

    public interface IShipmentLabelService
    {
        /// <summary>
        /// The mode staff chose (SiteSettings <c>Shipping.LabelMode</c>). Until they choose: Automatic when the old
        /// <c>Shipping:AutoLabels</c> setting is true, else Off.
        /// </summary>
        Task<LabelMode> ModeAsync();

        /// <summary>Saves the mode. Automatic then asks only for orders paid from this moment on.</summary>
        Task SetModeAsync(LabelMode mode, string? changedBy = null);

        /// <summary>
        /// One round of work: in Automatic, labels for newly paid orders; whenever labels are on, numbers and files for labels asked
        /// for, and where sent parcels are.
        /// </summary>
        Task<LabelRound> RunAsync(CancellationToken cancellation = default);

        /// <summary>
        /// Staff press "Zamów etykietę" (or ask again for one that fell to "by hand"). Never asks twice for an order that already has
        /// a label asked for, made, or a parcel on its way.
        /// </summary>
        Task<LabelAsk> RequestAsync(int orderId, CancellationToken cancellation = default);

        /// <summary>Whether the shop can ask this carrier for labels at all (a plug-in serves it).</summary>
        bool Connects(string? carrierCode);

        /// <summary>The label's PDF for printing, or null when there is none.</summary>
        Task<byte[]?> ReadLabelAsync(int orderId);
    }

    public record LabelRound(int Asked, int Ready, int ByHand, int Moved);

    /// <summary>
    /// A paid order gets its carrier label by itself. The rule, in order:
    /// the order's delivery choice names the carrier; a plug-in for that carrier asks it for a shipment; the carrier's
    /// number and label follow; and the order's state then follows the parcel (handed over = shipped, with the e-mail;
    /// delivered = delivered, which starts the 14 days for a return).
    /// Real payments ask the carrier's real system, test payments its test system (<see cref="ICarrierAccess"/>), so a test
    /// order never buys a real label.
    /// Whenever a step can't be done (no plug-in, no keys for that system, missing data, a carrier that is down three times, or
    /// an answer that leaves it unclear whether a shipment exists) the label is marked "by hand" with the reason, and staff
    /// type the tracking number as before. A shipment is never asked for twice by itself: a second one costs money.
    /// </summary>
    public class ShipmentLabelService : IShipmentLabelService
    {
        public const int MaxTries = 3;
        private const int PerRound = 10;
        private static readonly TimeSpan NewOrdersWithin = TimeSpan.FromDays(3);
        private static readonly TimeSpan NumberWithin = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan TrackEvery = TimeSpan.FromMinutes(30);

        private readonly IUnitOfWork _unitOfWork;
        private readonly IReadOnlyList<ICarrierLabelProvider> _plugins;
        private readonly ICarrierAccess _access;
        private readonly IOrderNotifier _notify;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ShipmentLabelService> _logger;
        private readonly string _folder;

        public ShipmentLabelService(IUnitOfWork unitOfWork, IEnumerable<ICarrierLabelProvider> plugins, ICarrierAccess access, IOrderNotifier notify,
            IConfiguration configuration, IHostEnvironment environment, ILogger<ShipmentLabelService> logger)
        {
            _unitOfWork = unitOfWork;
            _plugins = plugins.ToList();
            _access = access;
            _notify = notify;
            _configuration = configuration;
            _logger = logger;
            // Labels carry a customer's name and address: outside wwwroot, served only to staff
            _folder = Path.Combine(environment.ContentRootPath, "private", "labels");
        }

        public const string ModeKey = "Shipping.LabelMode";

        public async Task<LabelMode> ModeAsync() => (await ReadModeAsync()).Mode;

        /// <summary>The mode, and since when staff chose it (null for the old setting): Automatic never reaches back before it.</summary>
        private async Task<(LabelMode Mode, DateTime? Since)> ReadModeAsync()
        {
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == ModeKey)).FirstOrDefault();
            if (row != null && Enum.TryParse<LabelMode>(row.Value, ignoreCase: true, out var mode) && Enum.IsDefined(mode))
                return (mode, row.UpdatedAt);
            return (_configuration.GetValue("Shipping:AutoLabels", false) ? LabelMode.Automatic : LabelMode.Off, null);
        }

        public async Task SetModeAsync(LabelMode mode, string? changedBy = null)
        {
            var row = (await _unitOfWork.SiteSettings.FindAsync(s => s.Key == ModeKey)).FirstOrDefault();
            if (row == null)
                await _unitOfWork.SiteSettings.AddAsync(new SiteSetting
                {
                    Key = ModeKey, Value = mode.ToString(), Category = "Shipping", UpdatedBy = changedBy, UpdatedAt = DateTime.UtcNow,
                    Description = "How carrier labels are made: Off, Button or Automatic"
                });
            else if (row.Value != mode.ToString())
            {
                row.Value = mode.ToString();
                row.UpdatedAt = DateTime.UtcNow;
                row.UpdatedBy = changedBy;
            }
            else return;  // the same choice saved again keeps its date
            await _unitOfWork.SaveChangesAsync();
        }

        public async Task<LabelRound> RunAsync(CancellationToken cancellation = default)
        {
            var (mode, modeSince) = await ReadModeAsync();
            if (mode == LabelMode.Off) return new LabelRound(0, 0, 0, 0);
            var asked = 0; var ready = 0; var byHand = 0; var moved = 0;
            var now = DateTime.UtcNow;

            // 1. Newly paid orders, and those whose carrier was down last time: only when the shop asks by itself, and only for
            //    orders paid after staff switched it on (an order already packed by hand must not get a second, paid label)
            var since = now - NewOrdersWithin;
            if (modeSince > since) since = modeSince.Value;
            var orders = mode != LabelMode.Automatic ? new List<Order>() : (await _unitOfWork.Orders.FindAsync(o => o.PaymentStatus == "paid" && o.OrderStatus == "processing"
                    && o.ShippingRateId != null && o.CreatedAt >= since))
                .OrderBy(o => o.CreatedAt).ToList();
            if (orders.Count > 0)
            {
                var ids = orders.Select(o => o.Id).ToList();
                var started = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => ids.Contains(s.OrderId))).ToDictionary(s => s.OrderId);
                foreach (var order in orders.Where(o => !started.TryGetValue(o.Id, out var s) || (s.LabelState == LabelState.None && s.LabelAttempts is > 0 and < MaxTries)).Take(PerRound))
                {
                    if (cancellation.IsCancellationRequested) break;
                    var state = await AskAsync(order, started.GetValueOrDefault(order.Id), cancellation);
                    asked++;
                    if (state == LabelState.Ready) ready++;
                    if (state == LabelState.Manual) byHand++;
                }
            }

            // 2. Asked for, no number yet
            foreach (var shipment in (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.LabelState == LabelState.Requested)).ToList())
            {
                if (cancellation.IsCancellationRequested) break;
                var state = await CollectAsync(shipment, now, cancellation);
                if (state == LabelState.Ready) ready++;
                if (state == LabelState.Manual) byHand++;
            }

            // 3. Labels made: has the carrier taken the parcel, has it arrived?
            var due = now - TrackEvery;
            // A number typed by hand is followed too, so a parcel sent the old way is still marked delivered by itself
            var notOlder = now.AddDays(-60);
            var sent = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => (s.LabelState == LabelState.Ready || s.Status == ShipmentStatus.Shipped)
                    && s.TrackingNumber != null && s.Status != ShipmentStatus.Delivered && s.UpdatedAt <= due && s.CreatedAt >= notOlder))
                .OrderBy(s => s.UpdatedAt).Take(PerRound * 3).ToList();
            foreach (var shipment in sent)
            {
                if (cancellation.IsCancellationRequested) break;
                if (await FollowAsync(shipment, cancellation)) moved++;
            }

            return new LabelRound(asked, ready, byHand, moved);
        }

        public async Task<LabelAsk> RequestAsync(int orderId, CancellationToken cancellation = default)
        {
            if (await ModeAsync() == LabelMode.Off) return LabelAsk.Off;
            var order = await _unitOfWork.Orders.GetByIdAsync(orderId);
            if (order == null || order.PaymentStatus != "paid" || order.OrderStatus != "processing" || order.ShippingRateId == null)
                return LabelAsk.NotPossible;

            var shipment = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.OrderId == orderId)).FirstOrDefault();
            if (!CanAsk(order, shipment)) return LabelAsk.AlreadyAsked;
            if (shipment != null)
            {
                shipment.LabelAttempts = 0;
                shipment.LabelState = LabelState.None;
                shipment.LabelNote = null;
                shipment.CarrierShipmentId = null;
            }

            await AskAsync(order, shipment, cancellation);
            return LabelAsk.Asked;
        }

        public bool Connects(string? carrierCode) => carrierCode != null && _plugins.Any(p => p.Handles(carrierCode));

        /// <summary>
        /// Whether "Zamów etykietę" may ask for this order: paid, waiting to leave, with a delivery choice, and no label asked for or
        /// made, no number typed and no parcel sent yet (a second shipment costs money). A label that fell to "by hand" may be asked again.
        /// </summary>
        public static bool CanAsk(Order order, OrderShipment? shipment) =>
            order.PaymentStatus == "paid" && order.OrderStatus == "processing" && order.ShippingRateId != null
            && (shipment == null
                || (shipment.ShippedAt == null && (shipment.LabelState == LabelState.Manual
                    || (shipment.LabelState == LabelState.None && string.IsNullOrWhiteSpace(shipment.TrackingNumber)))));

        public async Task<byte[]?> ReadLabelAsync(int orderId)
        {
            var shipment = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.OrderId == orderId)).FirstOrDefault();
            if (shipment?.LabelFile == null) return null;
            var path = Path.Combine(_folder, Path.GetFileName(shipment.LabelFile));
            return File.Exists(path) ? await File.ReadAllBytesAsync(path) : null;
        }

        // ---------- the three steps ----------

        private async Task<LabelState> AskAsync(Order order, OrderShipment? shipment, CancellationToken cancellation)
        {
            var rate = await _unitOfWork.Repository<ShippingRate>().GetByIdAsync(order.ShippingRateId!.Value);
            var carrier = rate == null ? null : await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(rate.ShippingProviderId);
            if (rate == null || carrier == null) return LabelState.None;  // a delivery choice that no longer exists: left to staff, as before

            if (shipment == null)
            {
                shipment = new OrderShipment
                {
                    OrderId = order.Id, ShippingProviderId = carrier.Id, ShippingRateId = rate.Id,
                    ShippingCost = order.ShippingCost, Status = ShipmentStatus.Pending, CreatedAt = DateTime.UtcNow
                };
                await _unitOfWork.Repository<OrderShipment>().AddAsync(shipment);
            }

            var plugin = _plugins.FirstOrDefault(p => p.Handles(carrier.Code));
            if (plugin == null) return await ByHandAsync(shipment, LabelWhy.NoPlugin, null);
            // Real payments ask the carrier's real system, test payments its test system; without the keys for it, by hand
            var link = _access.For(carrier);
            if (link.Carrier == null)
                return await ByHandAsync(shipment, link.Keys == CarrierKeys.TestMissing ? LabelWhy.NoTestKeys : LabelWhy.NotSetUp, null);

            // Written down before the call: if the shop stops in the middle, this row says "asked", and nothing asks twice
            shipment.LabelState = LabelState.Requested;
            shipment.LabelRequestedAt = DateTime.UtcNow;
            shipment.LabelAttempts++;
            shipment.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();

            var answer = await plugin.CreateAsync(link.Carrier, new ParcelRequest(
                order.OrderNumber, order.CustomerName, order.CustomerEmail, order.CustomerPhone,
                order.ShippingAddress, order.ShippingCity, order.ShippingPostalCode, order.ShippingCountry,
                LockerCode: null), cancellation);  // the payment page doesn't ask for a Paczkomat yet

            switch (answer.Outcome)
            {
                case CarrierOutcome.Accepted:
                    shipment.CarrierShipmentId = answer.ShipmentId;
                    shipment.TrackingNumber = answer.TrackingNumber ?? shipment.TrackingNumber;
                    shipment.Status = ShipmentStatus.Processing;
                    shipment.UpdatedAt = DateTime.UtcNow;
                    await _unitOfWork.SaveChangesAsync();
                    _logger.LogInformation("Order {OrderId}: {Carrier} took the shipment {ShipmentId}", order.Id, carrier.Code, answer.ShipmentId);
                    return LabelState.Requested;

                case CarrierOutcome.Down when shipment.LabelAttempts < MaxTries:
                    // Nothing was made: try again next round
                    shipment.LabelState = LabelState.None;
                    shipment.UpdatedAt = DateTime.UtcNow;
                    await _unitOfWork.SaveChangesAsync();
                    _logger.LogWarning("Order {OrderId}: {Carrier} didn't answer (try {Try}): {Detail}", order.Id, carrier.Code, shipment.LabelAttempts, answer.Detail);
                    return LabelState.None;

                default:
                    return await ByHandAsync(shipment, answer.Why ?? LabelWhy.CarrierRefused, answer.Detail);
            }
        }

        private async Task<LabelState> CollectAsync(OrderShipment shipment, DateTime now, CancellationToken cancellation)
        {
            var late = shipment.LabelRequestedAt == null || now - shipment.LabelRequestedAt > NumberWithin;
            // Asked, and the shop stopped before the carrier's answer was saved: whether a shipment exists is unknown
            if (shipment.CarrierShipmentId == null)
                return late ? await ByHandAsync(shipment, LabelWhy.CarrierUnsure, "no answer was saved") : LabelState.Requested;

            var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(shipment.ShippingProviderId);
            var plugin = carrier == null ? null : _plugins.FirstOrDefault(p => p.Handles(carrier.Code));
            if (carrier == null || plugin == null) return await ByHandAsync(shipment, LabelWhy.NoPlugin, null);
            var link = _access.For(carrier);
            if (link.Carrier == null)
                return await ByHandAsync(shipment, link.Keys == CarrierKeys.TestMissing ? LabelWhy.NoTestKeys : LabelWhy.NotSetUp, null);

            var answer = await plugin.ReadAsync(link.Carrier, shipment.CarrierShipmentId, cancellation);
            if (answer.Outcome == CarrierOutcome.Accepted && answer.TrackingNumber != null)
            {
                shipment.TrackingNumber = answer.TrackingNumber;
                if (answer.Label is { Length: > 0 })
                {
                    Directory.CreateDirectory(_folder);
                    var name = $"label_{shipment.OrderId}_{Guid.NewGuid():N}.pdf";
                    await File.WriteAllBytesAsync(Path.Combine(_folder, name), answer.Label, cancellation);
                    shipment.LabelFile = name;
                    shipment.LabelState = LabelState.Ready;
                    shipment.LabelNote = null;
                    shipment.UpdatedAt = DateTime.UtcNow;
                    await _unitOfWork.SaveChangesAsync();
                    return LabelState.Ready;
                }
            }

            if (late) return await ByHandAsync(shipment, LabelWhy.CarrierSlow, answer.Detail);
            if (answer.TrackingNumber != null) await _unitOfWork.SaveChangesAsync();
            return LabelState.Requested;
        }

        /// <summary>Moves the order with its parcel. True when something changed.</summary>
        private async Task<bool> FollowAsync(OrderShipment shipment, CancellationToken cancellation)
        {
            var order = await _unitOfWork.Orders.GetByIdAsync(shipment.OrderId);
            var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(shipment.ShippingProviderId);
            var plugin = carrier == null ? null : _plugins.FirstOrDefault(p => p.Handles(carrier.Code));
            var link = carrier == null ? null : _access.For(carrier).Carrier;
            if (order == null || carrier == null || link == null || plugin == null) return false;

            shipment.UpdatedAt = DateTime.UtcNow;  // asked now; not again for a while
            // A cancelled or refunded order's parcel is staff's to sort out
            var progress = order.OrderStatus is "processing" or "shipped"
                ? await plugin.TrackAsync(link, shipment.TrackingNumber!, cancellation)
                : CarrierProgress.Unknown;

            var changed = false;
            if (progress is CarrierProgress.OnTheWay or CarrierProgress.Delivered && order.OrderStatus == "processing")
            {
                order.OrderStatus = "shipped";
                order.ShippedAt = shipment.ShippedAt = DateTime.UtcNow;
                shipment.Status = ShipmentStatus.Shipped;
                changed = true;
            }
            if (progress == CarrierProgress.Delivered && order.OrderStatus == "shipped")
            {
                order.OrderStatus = "delivered";
                order.DeliveredAt = shipment.DeliveredAt = shipment.ActualDeliveryDate = DateTime.UtcNow;
                shipment.Status = ShipmentStatus.Delivered;
                changed = true;
            }
            if (changed) _unitOfWork.Orders.Update(order);
            await _unitOfWork.SaveChangesAsync();

            if (changed && order.OrderStatus == "shipped")
            {
                var url = string.IsNullOrEmpty(carrier.TrackingUrlTemplate)
                    ? null
                    : carrier.TrackingUrlTemplate.Replace("{trackingNumber}", Uri.EscapeDataString(shipment.TrackingNumber!));
                await _notify.ShippedAsync(order, carrier.Name, shipment.TrackingNumber, url);
            }
            return changed;
        }

        private async Task<LabelState> ByHandAsync(OrderShipment shipment, string why, string? detail)
        {
            shipment.LabelState = LabelState.Manual;
            shipment.LabelNote = why;
            shipment.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
            _logger.LogWarning("Order {OrderId}: the label is to be made by hand ({Why}). {Detail}", shipment.OrderId, why, detail);
            return LabelState.Manual;
        }
    }
}
