using Kokomija.Entity;

namespace Kokomija.Services.Carriers
{
    /// <summary>
    /// One carrier's API, behind the shop's own words. A new carrier is a new class that implements this and one line
    /// in Program.cs; ShipmentLabelService never knows which carrier it is talking to.
    /// </summary>
    public interface ICarrierLabelProvider
    {
        /// <summary>Whether this plug-in serves the carrier with this code (ShippingProvider.Code).</summary>
        bool Handles(string carrierCode);

        /// <summary>Asks the carrier for a shipment. Never throws: every failure is an answer.</summary>
        Task<CarrierAnswer> CreateAsync(ShippingProvider carrier, ParcelRequest parcel, CancellationToken cancellation);

        /// <summary>The shipment's number and label, once the carrier has them. Without them yet: Accepted with neither.</summary>
        Task<CarrierAnswer> ReadAsync(ShippingProvider carrier, string carrierShipmentId, CancellationToken cancellation);

        /// <summary>Where the parcel is, in the three steps the shop acts on.</summary>
        Task<CarrierProgress> TrackAsync(ShippingProvider carrier, string trackingNumber, CancellationToken cancellation);
    }

    /// <summary>What the carrier needs to know about one order's parcel.</summary>
    public record ParcelRequest(
        string Reference,
        string? Name,
        string Email,
        string? Phone,
        string? AddressLine,
        string? City,
        string? PostalCode,
        string? Country,
        string? LockerCode);

    public enum CarrierOutcome
    {
        /// <summary>The carrier took the shipment.</summary>
        Accepted,
        /// <summary>The carrier (or the plug-in, before calling) said no to this parcel's data. Trying again won't help.</summary>
        Refused,
        /// <summary>The carrier didn't answer and nothing was created: safe to try again.</summary>
        Down,
        /// <summary>The call was cut off, so the shipment may or may not exist. Never tried again: a second one would cost money.</summary>
        Unsure
    }

    /// <summary><paramref name="Why"/> is a short code staff see explained (resx AdminLabel_Why_{code}); <paramref name="Detail"/> goes to the log.</summary>
    public record CarrierAnswer(
        CarrierOutcome Outcome,
        string? ShipmentId = null,
        string? TrackingNumber = null,
        byte[]? Label = null,
        string? Why = null,
        string? Detail = null);

    public enum CarrierProgress
    {
        /// <summary>The carrier doesn't answer or says something the shop doesn't act on.</summary>
        Unknown,
        /// <summary>A label exists; the parcel hasn't been handed over.</summary>
        LabelOnly,
        /// <summary>The carrier has the parcel.</summary>
        OnTheWay,
        Delivered
    }

    /// <summary>Why a label is made by hand: the codes behind resx AdminLabel_Why_{code}.</summary>
    public static class LabelWhy
    {
        public const string NoPlugin = "no_plugin";
        public const string NotSetUp = "not_set_up";
        /// <summary>Test payments, and no test keys for the carrier's test system.</summary>
        public const string NoTestKeys = "no_test_keys";
        public const string NoLocker = "no_locker";
        public const string NoPhone = "no_phone";
        public const string Address = "address";
        public const string CarrierRefused = "carrier_refused";
        public const string CarrierDown = "carrier_down";
        public const string CarrierUnsure = "carrier_unsure";
        public const string CarrierSlow = "carrier_slow";
    }
}
