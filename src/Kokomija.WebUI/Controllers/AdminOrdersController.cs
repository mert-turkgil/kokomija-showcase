using System.Globalization;
using System.Linq.Expressions;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Orders for the shop staff (admin roadmap 4.3): the list by what to do next, and one order with the actions its
/// state allows: send it (carrier + tracking number), mark it delivered, refund all or part (OrderRefundService, the
/// same rule as the Stripe webhook), cancel an unsent order (full refund, the stock goes back).
/// </summary>
// Packing and customer service read orders too; sending a parcel needs Packing, money the shop's own staff (StaffRoles)
[Authorize(Roles = StaffRoles.Orders)]
public class AdminOrdersController : Controller
{
    private const int PageSize = 25;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IOrderRefundService _refunds;
    private readonly ILocalizationService _l;
    private readonly IWebHostEnvironment _environment;
    private readonly IAdminWorkService _work;
    private readonly ILogger<AdminOrdersController> _logger;

    public AdminOrdersController(IUnitOfWork unitOfWork, IOrderRefundService refunds, ILocalizationService localizer,
        IWebHostEnvironment environment, IAdminWorkService work, ILogger<AdminOrdersController> logger)
    {
        _work = work;
        _unitOfWork = unitOfWork;
        _refunds = refunds;
        _l = localizer;
        _environment = environment;
        _logger = logger;
    }

    // What each tab shows
    private static Expression<Func<Order, bool>> TabFilter(string tab) => tab switch
    {
        "toship" => o => o.PaymentStatus == "paid" && (o.OrderStatus == "processing" || o.OrderStatus == "pending"),
        "shipped" => o => o.OrderStatus == "shipped",
        "delivered" => o => o.OrderStatus == "delivered",
        "cancelled" => o => o.OrderStatus == "cancelled" || o.PaymentStatus == "refunded",
        _ => o => true
    };

    public async Task<IActionResult> Index(string? tab = null, string? q = null, int page = 1)
    {
        tab = AdminOrdersViewModel.Tabs.Contains(tab) ? tab! : "toship";
        var model = new AdminOrdersViewModel { Tab = tab, Query = q?.Trim() };
        foreach (var t in AdminOrdersViewModel.Tabs)
            model.Counts[t] = await _unitOfWork.Orders.CountAsync(TabFilter(t));

        var orders = (await _unitOfWork.Orders.FindAsync(TabFilter(tab), o => o.OrderItems)).AsEnumerable();
        if (!string.IsNullOrEmpty(model.Query))
        {
            var term = model.Query;
            orders = orders.Where(o => o.OrderNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (o.CustomerName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || o.CustomerEmail.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        var list = orders.OrderByDescending(o => o.CreatedAt).ToList();
        var openReturns = (await _unitOfWork.ReturnRequests.FindAsync(r => r.Status == ReturnRequestStatus.Pending || r.Status == ReturnRequestStatus.UnderReview))
            .Select(r => r.OrderId).ToHashSet();

        model.Total = list.Count;
        model.TotalPages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)PageSize));
        model.Page = Math.Clamp(page, 1, model.TotalPages);
        model.Orders = list.Skip((model.Page - 1) * PageSize).Take(PageSize).Select(o => new AdminOrderRow(
            o.Id, o.OrderNumber, ShopClock.ToShopTime(o.CreatedAt),
            string.IsNullOrWhiteSpace(o.CustomerName) ? o.CustomerEmail : o.CustomerName!, o.CustomerEmail,
            o.OrderItems.Sum(i => i.Quantity), o.TotalAmount, o.RefundedAmount, o.ShippingMethod, o.OrderStatus, o.PaymentStatus,
            openReturns.Contains(o.Id))).ToList();
        return View(model);
    }

    /// <summary>The packing list to print and put in the parcel: what goes in and where it goes, no prices.</summary>
    [HttpGet]
    public async Task<IActionResult> PackingSlip(int id, [FromServices] ICompanyProfileService company)
    {
        var order = await _unitOfWork.Orders.GetOrderWithFullDetailsAsync(id);
        if (order == null) return NotFound();
        var profile = await company.GetAsync();

        return View(new PackingSlipViewModel
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            OrderBarcodeSvg = Barcodes.IsCode128Text(order.OrderNumber) ? Barcodes.Code128Svg(order.OrderNumber, order.OrderNumber, withText: false) : string.Empty,
            PlacedAt = order.CreatedAt,
            DeliveryMethod = order.ShippingMethod,
            CustomerName = order.CustomerName,
            ShipTo = new[] { order.ShippingAddress, $"{order.ShippingPostalCode} {order.ShippingCity}".Trim(), order.ShippingState, order.ShippingCountry }
                .Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line!).ToList(),
            CustomerPhone = order.CustomerPhone,
            ShopName = profile.DisplayName,
            ShopAddress = profile.Address,
            Lines = order.OrderItems.OrderBy(i => i.Id).Select(i => new PackingLine(
                i.ProductName,
                string.Join(" · ", new[] { i.ProductVariant?.Color != null ? SwatchColours.LocalName(i.ProductVariant.Color, _l) : i.Color, i.ProductVariant?.Size?.Name ?? i.Size }
                    .Where(s => !string.IsNullOrWhiteSpace(s))),
                i.ProductVariant?.SKU ?? string.Empty,
                i.Quantity)).ToList()
        });
    }

    public async Task<IActionResult> Details(int id)
    {
        var model = await LoadAsync(id);
        if (model == null) return NotFound();
        model.Notice = TempData["OrderNotice"] as string;
        model.Error = TempData["OrderError"] as string;
        return View(model);
    }

    // ---------- Send ----------
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Packing)]
    public async Task<IActionResult> Ship(int id, int carrierId, string? trackingNumber, [FromServices] IOrderNotifier notify)
    {
        var order = await _unitOfWork.Orders.GetByIdAsync(id);
        if (order == null) return NotFound();
        if (order.PaymentStatus != "paid" || order.OrderStatus is not ("processing" or "pending"))
            return Back(id, error: _l["AdminOrder_CannotShip"]);

        var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(carrierId);
        if (carrier == null) return Back(id, error: _l["AdminOrder_ChooseCarrier"]);
        trackingNumber = string.IsNullOrWhiteSpace(trackingNumber) ? null : trackingNumber.Trim();
        if (trackingNumber is { Length: > 100 }) return Back(id, error: _l["AdminOrder_TrackingTooLong"]);

        // A shipment needs a rate: the one the shopper chose when it belongs to this carrier, else the carrier's first
        var rates = (await _unitOfWork.Repository<ShippingRate>().FindAsync(r => r.ShippingProviderId == carrier.Id)).ToList();
        var rate = rates.FirstOrDefault(r => r.Id == order.ShippingRateId) ?? rates.OrderBy(r => r.Id).FirstOrDefault();
        if (rate == null) return Back(id, error: _l["AdminOrder_CarrierHasNoRate"]);

        var shipment = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.OrderId == id)).FirstOrDefault();
        if (shipment == null)
        {
            shipment = new OrderShipment { OrderId = id, CreatedAt = DateTime.UtcNow, ShippingCost = order.ShippingCost };
            await _unitOfWork.Repository<OrderShipment>().AddAsync(shipment);
        }
        shipment.ShippingProviderId = carrier.Id;
        shipment.ShippingRateId = rate.Id;
        shipment.TrackingNumber = trackingNumber;
        shipment.Status = ShipmentStatus.Shipped;
        shipment.ShippedAt = DateTime.UtcNow;
        shipment.EstimatedDeliveryDate = DateTime.UtcNow.AddDays(rate.MaxDeliveryDays > 0 ? rate.MaxDeliveryDays : 5);
        shipment.UpdatedAt = DateTime.UtcNow;

        order.OrderStatus = "shipped";
        order.ShippedAt = DateTime.UtcNow;
        _unitOfWork.Orders.Update(order);
        await _unitOfWork.SaveChangesAsync();

        var trackingUrl = trackingNumber != null && !string.IsNullOrEmpty(carrier.TrackingUrlTemplate)
            ? carrier.TrackingUrlTemplate.Replace("{trackingNumber}", Uri.EscapeDataString(trackingNumber))
            : null;
        await notify.ShippedAsync(order, carrier.Name, trackingNumber, trackingUrl);
        return Back(id, notice: _l["AdminOrder_Shipped"]);
    }

    /// <summary>The carrier's label, for printing. Kept outside wwwroot: it carries the customer's name and address.</summary>
    [HttpGet]
    public async Task<IActionResult> Label(int id, [FromServices] Kokomija.Services.Carriers.IShipmentLabelService labels)
    {
        var pdf = await labels.ReadLabelAsync(id);
        if (pdf == null) return Back(id, error: _l["AdminLabel_NoFile"]);
        Response.Headers.CacheControl = "no-store";
        return File(pdf, "application/pdf");
    }

    /// <summary>"Zamów etykietę": asks the order's carrier for a label (or again, for one that fell to "by hand").</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Packing)]
    public async Task<IActionResult> LabelRequest(int id, [FromServices] Kokomija.Services.Carriers.IShipmentLabelService labels)
    {
        // Not cancelled when the browser leaves: once the shop has asked, the carrier's answer must be saved
        return await labels.RequestAsync(id) switch
        {
            Kokomija.Services.Carriers.LabelAsk.Off => Back(id, error: _l["AdminLabel_RetryOff"]),
            Kokomija.Services.Carriers.LabelAsk.Asked => Back(id, notice: _l["AdminLabel_RetryDone"]),
            _ => Back(id, error: _l["AdminLabel_RetryNothing"]),
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Packing)]
    public async Task<IActionResult> Tracking(int id, string? trackingNumber)
    {
        var shipment = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.OrderId == id)).FirstOrDefault();
        if (shipment == null) return Back(id, error: _l["AdminOrder_NoShipment"]);
        trackingNumber = string.IsNullOrWhiteSpace(trackingNumber) ? null : trackingNumber.Trim();
        if (trackingNumber is { Length: > 100 }) return Back(id, error: _l["AdminOrder_TrackingTooLong"]);
        shipment.TrackingNumber = trackingNumber;
        shipment.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        return Back(id, notice: _l["AdminOrder_TrackingSaved"]);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Packing)]
    public async Task<IActionResult> Delivered(int id)
    {
        var order = await _unitOfWork.Orders.GetByIdAsync(id);
        if (order == null) return NotFound();
        if (order.OrderStatus != "shipped") return Back(id, error: _l["AdminOrder_CannotDeliver"]);

        order.OrderStatus = "delivered";
        order.DeliveredAt = DateTime.UtcNow;
        var shipment = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.OrderId == id)).FirstOrDefault();
        if (shipment != null)
        {
            shipment.Status = ShipmentStatus.Delivered;
            shipment.DeliveredAt = shipment.ActualDeliveryDate = DateTime.UtcNow;
            shipment.UpdatedAt = DateTime.UtcNow;
        }
        _unitOfWork.Orders.Update(order);
        await _unitOfWork.SaveChangesAsync();
        return Back(id, notice: _l["AdminOrder_DeliveredDone"]);
    }

    // ---------- Money ----------
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Shop)]
    public async Task<IActionResult> Refund(int id, string? amount, string? reason, string? note)
    {
        var value = ParseMoney(amount);
        if (value == null) return Back(id, error: _l["AdminOrder_RefundAmountInvalid"]);
        // The customer is told by e-mail ("Zwróciliśmy pieniądze"); a cancellation and a return send their own
        var result = await _refunds.RefundAsync(id, value.Value, reason ?? "requested_by_customer", note, tellCustomer: true);
        return result.Success
            ? Back(id, notice: string.Format(_l[result.FullyRefunded ? "AdminOrder_RefundedFull" : "AdminOrder_RefundedPart"], Pln(value.Value)))
            : Back(id, error: RefundError(result));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = StaffRoles.Shop)]
    public async Task<IActionResult> Cancel(int id, [FromServices] IOrderCancellation cancellation, [FromServices] IOrderNotifier notify)
    {
        var result = await cancellation.CancelAsync(id, "staff");
        if (result.Problem == RefundProblem.OrderNotFound) return NotFound();
        if (result.Problem == RefundProblem.TooLate) return Back(id, error: _l["AdminOrder_CannotCancel"]);
        if (!result.Success) return Back(id, error: RefundError(result));

        var order = await _unitOfWork.Orders.GetByIdAsync(id);
        if (order != null) await notify.CancelledAsync(order);
        return Back(id, notice: _l["AdminOrder_Cancelled"]);
    }

    // ---------- helpers ----------

    private IActionResult Back(int id, string? notice = null, string? error = null)
    {
        _work.Forget();
        if (notice != null) TempData["OrderNotice"] = notice;
        if (error != null) TempData["OrderError"] = error;
        return RedirectToAction(nameof(Details), new { id });
    }

    private string RefundError(RefundResult result) => result.Problem switch
    {
        RefundProblem.NothingLeft => _l["AdminOrder_RefundNothingLeft"],
        RefundProblem.AmountInvalid => _l["AdminOrder_RefundAmountInvalid"],
        RefundProblem.DemoOrder => _l["AdminOrder_RefundDemo"],
        RefundProblem.NotPaid => _l["AdminOrder_RefundNotPaid"],
        RefundProblem.Stripe => string.Format(_l["AdminOrder_RefundStripe"], result.StripeMessage),
        _ => _l["AdminProducts_SaveFailed"]
    };

    // Orders keep the colour as it was stored (English): shown through the same names as the shop
    private string? ColourName(string? colour) =>
        string.IsNullOrWhiteSpace(colour) ? colour : SwatchColours.LocalName(new Color { Name = colour }, _l);

    private static string Pln(decimal v) => v.ToString(v % 1 == 0 ? "C0" : "C2", CultureInfo.GetCultureInfo("pl-PL"));

    private static decimal? ParseMoney(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalised = text.Trim().Replace(" ", "").Replace("zł", "", StringComparison.OrdinalIgnoreCase).Replace(',', '.');
        return decimal.TryParse(normalised, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0
            ? Math.Round(value, 2, MidpointRounding.AwayFromZero)
            : null;
    }

    private async Task<AdminOrderDetailsViewModel?> LoadAsync(int id)
    {
        var order = await _unitOfWork.Orders.GetOrderWithFullDetailsAsync(id);
        if (order == null) return null;

        var shipment = (await _unitOfWork.Repository<OrderShipment>().FindAsync(s => s.OrderId == id, s => s.ShippingProvider)).FirstOrDefault();
        var carriers = (await _unitOfWork.Repository<ShippingProvider>().FindAsync(p => p.IsActive)).OrderBy(p => p.Name).ToList();
        int? suggested = null;
        if (order.ShippingRateId is int rateId)
            suggested = (await _unitOfWork.Repository<ShippingRate>().GetByIdAsync(rateId))?.ShippingProviderId;
        var isDemo = string.IsNullOrEmpty(order.StripePaymentIntentId) || order.StripePaymentIntentId.StartsWith("demo", StringComparison.OrdinalIgnoreCase);

        var model = new AdminOrderDetailsViewModel
        {
            Order = order,
            PlacedAt = ShopClock.ToShopTime(order.CreatedAt),
            Items = order.OrderItems.Select(i => new AdminOrderItemRow(
                i.ProductName, i.Size ?? i.ProductVariant?.Size?.Name, ColourName(i.Color ?? i.ProductVariant?.Color?.Name), i.ProductVariant?.SKU,
                i.Quantity, i.UnitPrice, i.TotalPrice,
                WebImages.Existing(_environment, i.ProductVariant?.Product?.Images?.OrderBy(img => img.DisplayOrder).FirstOrDefault()?.ImageUrl),
                i.ProductVariant?.ProductId)).ToList(),
            Shipment = shipment,
            TrackingUrl = shipment?.TrackingNumber != null && !string.IsNullOrEmpty(shipment.ShippingProvider?.TrackingUrlTemplate)
                ? shipment.ShippingProvider.TrackingUrlTemplate.Replace("{trackingNumber}", Uri.EscapeDataString(shipment.TrackingNumber))
                : null,
            Carriers = carriers,
            SuggestedCarrierId = suggested ?? carriers.FirstOrDefault()?.Id,
            Returns = (await _unitOfWork.ReturnRequests.FindAsync(r => r.OrderId == id)).OrderByDescending(r => r.RequestedAt).ToList(),
            CouponCode = order.Coupon?.Code,
            CustomerId = order.UserId,
            CustomerVipTier = order.User?.VipTier,
            // The developer's share is the developer's business (decision 2026-11-01), not the shop owner's daily view
            Earning = await HttpContext.IsDeveloperAsync() ? (await _unitOfWork.DeveloperEarnings.FindAsync(e => e.OrderId == id)).FirstOrDefault() : null,
            Refundable = OrderRefundService.Refundable(order),
            IsDemo = isDemo,
        };
        var labels = HttpContext.RequestServices.GetRequiredService<Kokomija.Services.Carriers.IShipmentLabelService>();
        model.LabelMode = await labels.ModeAsync();
        var orderCarrier = carriers.FirstOrDefault(c => c.Id == suggested)
            ?? (suggested is int carrierId ? await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(carrierId) : null);
        model.LabelCarrier = orderCarrier?.Name;
        // The button shows only where pressing it can make a label: labels on, a carrier the shop is connected to, nothing asked yet
        model.CanAskLabel = model.LabelMode != Kokomija.Services.Carriers.LabelMode.Off && labels.Connects(orderCarrier?.Code)
            && Kokomija.Services.Carriers.ShipmentLabelService.CanAsk(order, shipment) && !isDemo;
        // What this person may press: parcels for packing, money and the customer's account for the shop's own staff
        model.MayPack = StaffRoles.Allows(User, StaffRoles.Packing);
        model.IsShopStaff = StaffRoles.IsShopStaff(User);
        model.CanAskLabel &= model.MayPack;
        model.CanShip = model.MayPack && order.PaymentStatus == "paid" && order.OrderStatus is "processing" or "pending";
        model.CanMarkDelivered = model.MayPack && order.OrderStatus == "shipped";
        model.CanCancel = model.IsShopStaff && order.OrderStatus is "processing" or "pending" && !isDemo;
        model.CanRefund = model.IsShopStaff && order.PaymentStatus is "paid" or "refunded" && model.Refundable > 0 && !isDemo;
        model.History = await HttpContext.RequestServices.GetRequiredService<IStaffActivity>()
            .OnAsync("AdminOrders", id.ToString(CultureInfo.InvariantCulture), StaffActionRules.OnOrder);
        return model;
    }
}
