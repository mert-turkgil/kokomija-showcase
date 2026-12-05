using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Kokomija.Entity
{
    /// <summary>Where a parcel's carrier label stands (ShipmentLabelService).</summary>
    public enum LabelState
    {
        /// <summary>Not asked for: automatic labels are off, or the carrier is to be tried again.</summary>
        None,
        /// <summary>The carrier was asked and its number and label are awaited.</summary>
        Requested,
        /// <summary>The label is stored and can be printed.</summary>
        Ready,
        /// <summary>To be made by hand; <see cref="OrderShipment.LabelNote"/> says why.</summary>
        Manual
    }

    public enum ShipmentStatus
    {
        Pending,
        Processing,
        Shipped,
        InTransit,
        OutForDelivery,
        Delivered,
        Failed,
        Returned
    }

    public class OrderShipment
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int OrderId { get; set; }

        [ForeignKey(nameof(OrderId))]
        public Order Order { get; set; } = null!;

        [Required]
        public int ShippingProviderId { get; set; }

        [ForeignKey(nameof(ShippingProviderId))]
        public ShippingProvider ShippingProvider { get; set; } = null!;

        [Required]
        public int ShippingRateId { get; set; }

        [ForeignKey(nameof(ShippingRateId))]
        public ShippingRate ShippingRate { get; set; } = null!;

        [MaxLength(100)]
        public string? TrackingNumber { get; set; }

        public LabelState LabelState { get; set; } = LabelState.None;

        /// <summary>The carrier's own id for the shipment, which its number and label are read by.</summary>
        [MaxLength(100)]
        public string? CarrierShipmentId { get; set; }

        /// <summary>Why the label is made by hand: a code from LabelWhy, shown to staff through resx.</summary>
        [MaxLength(40)]
        public string? LabelNote { get; set; }

        /// <summary>The label's file name in private/labels.</summary>
        [MaxLength(200)]
        public string? LabelFile { get; set; }

        /// <summary>How many times the carrier was asked; it is asked again by itself only when it made nothing.</summary>
        public int LabelAttempts { get; set; }

        public DateTime? LabelRequestedAt { get; set; }

        [Required]
        public ShipmentStatus Status { get; set; } = ShipmentStatus.Pending;

        public DateTime? EstimatedDeliveryDate { get; set; }

        public DateTime? ActualDeliveryDate { get; set; }

        [Required]
        [Column(TypeName = "decimal(18,2)")]
        public decimal ShippingCost { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal? Weight { get; set; } // in kg

        public DateTime? ShippedAt { get; set; }

        public DateTime? DeliveredAt { get; set; }

        [Required]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [Required]
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public ICollection<ShipmentTrackingEvent> TrackingEvents { get; set; } = new List<ShipmentTrackingEvent>();
    }
}
