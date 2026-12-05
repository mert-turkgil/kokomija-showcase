using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>
    /// The orders list (admin roadmap 4.3): tabs by what the staff do next (to ship, shipped, delivered, cancelled),
    /// search, and one row per order with the delivery the shopper chose.
    /// </summary>
    public class AdminOrdersViewModel
    {
        public static readonly string[] Tabs = { "toship", "shipped", "delivered", "cancelled", "all" };

        public string Tab { get; set; } = "toship";
        public string? Query { get; set; }
        public Dictionary<string, int> Counts { get; set; } = new();
        public List<AdminOrderRow> Orders { get; set; } = new();
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; }
        public int Total { get; set; }
    }

    public record AdminOrderRow(int Id, string Number, DateTime PlacedAt, string Customer, string Email, int Items,
        decimal Total, decimal Refunded, string? ShippingMethod, string OrderStatus, string PaymentStatus, bool HasOpenReturn);

    /// <summary>One order and the actions its state allows.</summary>
    public class AdminOrderDetailsViewModel
    {
        public Order Order { get; set; } = null!;
        public DateTime PlacedAt { get; set; }
        public List<AdminOrderItemRow> Items { get; set; } = new();
        public OrderShipment? Shipment { get; set; }
        public string? TrackingUrl { get; set; }
        public List<ShippingProvider> Carriers { get; set; } = new();
        public int? SuggestedCarrierId { get; set; }
        public List<Kokomija.Entity.ReturnRequest> Returns { get; set; } = new();
        public string? CouponCode { get; set; }
        public string? CustomerId { get; set; }
        public string? CustomerVipTier { get; set; }
        public DeveloperEarnings? Earning { get; set; }

        public decimal Refundable { get; set; }
        public bool CanShip { get; set; }
        public bool CanMarkDelivered { get; set; }
        public bool CanCancel { get; set; }
        public bool CanRefund { get; set; }
        public bool IsDemo { get; set; }

        /// <summary>The person may send parcels (StaffRoles.Packing): the parcel's number, its label, shipped and delivered.</summary>
        public bool MayPack { get; set; }

        /// <summary>The shop's own staff (Root, Admin): money and the customer's account.</summary>
        public bool IsShopStaff { get; set; }

        /// <summary>Who did what with this order in the panel, newest first (StaffAction).</summary>
        public IReadOnlyList<Kokomija.Services.StaffActionRow> History { get; set; } = Array.Empty<Kokomija.Services.StaffActionRow>();

        /// <summary>How labels are made (Przewoźnicy): Off, by the button, or by themselves after payment.</summary>
        public Kokomija.Services.Carriers.LabelMode LabelMode { get; set; }

        /// <summary>The carrier of the delivery the shopper chose.</summary>
        public string? LabelCarrier { get; set; }

        /// <summary>"Zamów etykietę" can ask this order's carrier now (<c>ShipmentLabelService.CanAsk</c>, and the carrier is connected).</summary>
        public bool CanAskLabel { get; set; }

        public Dictionary<string, string> Errors { get; set; } = new();
        public string? Notice { get; set; }
        public string? Error { get; set; }
    }

    public record AdminOrderItemRow(string Name, string? Size, string? Colour, string? Sku, int Quantity, decimal UnitPrice,
        decimal Total, string? PhotoUrl, int? ProductId);
}
