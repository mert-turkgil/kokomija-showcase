using Kokomija.Services;

namespace Kokomija.Models.ViewModels.Admin
{
    // ---------- Delivery ----------
    public class AdminShippingViewModel
    {
        public List<AdminRateRow> Rates { get; set; } = new();
    }

    public record AdminRateRow(int Id, string Name, string Carrier, decimal Price, decimal? FreeFrom, int DaysMin, int DaysMax,
        string? Country, bool IsActive, bool CarrierActive);

    public class AdminRateFormViewModel
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public int ProviderId { get; set; }
        public string? Price { get; set; }
        public string? FreeFrom { get; set; }
        public int DaysMin { get; set; } = 1;
        public int DaysMax { get; set; } = 3;
        /// <summary>"PL" or empty for every country the shop delivers to.</summary>
        public string? Country { get; set; } = "PL";
        public bool IsActive { get; set; } = true;
        public List<AdminCouponOption> Carriers { get; set; } = new();
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public record AdminCarrierRow(int Id, string Name, bool IsActive, bool HasTracking, int Rates, int Shipments);

    /// <summary>Przewoźnicy: how labels are made (off, by a button, automatically), and the carriers.</summary>
    public class AdminCarriersViewModel
    {
        public List<AdminCarrierRow> Carriers { get; set; } = new();
        public Kokomija.Services.Carriers.LabelMode LabelMode { get; set; }
        /// <summary>Active carriers the shop can order labels from (a plug-in serves them), with the system and keys it would use now.</summary>
        public List<AdminLabelCarrier> Connected { get; set; } = new();

        /// <summary>The shop takes real payments, so labels come from the carriers' real systems.</summary>
        public bool RealPayments { get; set; }
    }

    /// <summary>A carrier the shop can order labels from: real or test labels now, and whether the keys for them are there.</summary>
    public record AdminLabelCarrier(string Name, Kokomija.Services.Carriers.CarrierSystem System, Kokomija.Services.Carriers.CarrierKeys Keys);

    public class AdminCarrierFormViewModel
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public string? TrackingUrl { get; set; }
        public Dictionary<string, string> Errors { get; set; } = new();
    }

    // ---------- Money ----------
    public class AdminMoneyViewModel
    {
        public string Period { get; set; } = "month";
        public ShopMoneySummary Summary { get; set; } = new(0, 0, 0, 0, 0, 0);
        public decimal? DeveloperCommission { get; set; }
        public int ItemsSold { get; set; }
        public List<AdminMoneyBar> Bars { get; set; } = new();
        public List<AdminMoneyProduct> TopProducts { get; set; } = new();
    }

    /// <param name="Percent">Height against the best day or month in the period.</param>
    public record AdminMoneyBar(string Label, decimal Amount, int Percent);

    public record AdminMoneyProduct(string Name, int Quantity, decimal Amount);

    // ---------- Root ----------
    public class AdminDeveloperViewModel
    {
        public string? Rate { get; set; }
        public string? MinimumPayout { get; set; }
        public string Frequency { get; set; } = "Weekly";
        public bool AutoPayout { get; set; }
        public bool Configured { get; set; }
        public DateTime? ModifiedAt { get; set; }

        public decimal EarnedTotal { get; set; }
        public decimal EarnedThisMonth { get; set; }
        public decimal WaitingPayout { get; set; }
        public decimal PaidOut { get; set; }

        public bool HasAccount { get; set; }
        public string? AccountState { get; set; }

        public bool IsClosed { get; set; }
        public bool ClosedByDeveloper { get; set; }
        public string? ClosureReason { get; set; }
        public DateTime? ReopenAt { get; set; }

        /// <summary>What the photo worker has done since the site started (PhotoSizesWorker).</summary>
        public Kokomija.BackgroundServices.PhotoSizesProgress? Photos { get; set; }

        public Dictionary<string, string> Errors { get; set; } = new();
    }

    public class AdminEarningsViewModel
    {
        public int Page { get; set; }
        public int Pages { get; set; }
        public List<AdminEarningRow> Rows { get; set; } = new();
    }

    /// <param name="State">Pending, Processed, Failed or Cancelled.</param>
    public record AdminEarningRow(int OrderId, string OrderNumber, DateTime EarnedAt, decimal Gross, decimal Commission, decimal Reversed,
        string State, string? TransferId);

    /// <summary>One photo field (Views/Shared/_AdminFile).</summary>
    public record AdminFileField(string Id, string Name, bool Invalid = false, bool Multiple = false, bool Required = false);
}
