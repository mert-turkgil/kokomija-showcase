using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Kokomija.Services.Carriers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Delivery (admin roadmap 4.5): the options shoppers choose from and the carriers behind them. Checkout offers the rates
/// for Poland plus those for every country, so a rate is one or the other. The last option a shopper can pick can't be
/// switched off, or nobody could pay.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminShippingController : Controller
{
    private const string Poland = "PL";
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private readonly IShippingService _shipping;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AdminShippingController> _logger;

    public AdminShippingController(IShippingService shipping, IUnitOfWork unitOfWork, ILocalizationService localizer,
        IConfiguration configuration, ILogger<AdminShippingController> logger)
    {
        _shipping = shipping;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _configuration = configuration;
        _logger = logger;
    }

    // ---------- Rates ----------

    public async Task<IActionResult> Index()
    {
        var carriers = (await _unitOfWork.Repository<ShippingProvider>().GetAllAsync()).ToDictionary(p => p.Id);
        var rates = (await _unitOfWork.Repository<ShippingRate>().GetAllAsync())
            .OrderByDescending(r => r.IsActive).ThenBy(r => r.BasePrice)
            .Select(r => new AdminRateRow(r.Id, r.Name, carriers.GetValueOrDefault(r.ShippingProviderId)?.Name ?? string.Empty, r.BasePrice,
                r.FreeShippingThreshold, r.MinDeliveryDays, r.MaxDeliveryDays, r.CountryCode, r.IsActive,
                carriers.GetValueOrDefault(r.ShippingProviderId)?.IsActive == true))
            .ToList();
        return View(new AdminShippingViewModel { Rates = rates });
    }

    public async Task<IActionResult> CreateRate()
    {
        var model = new AdminRateFormViewModel();
        await FillAsync(model);
        return View("RateForm", model);
    }

    public async Task<IActionResult> EditRate(int id)
    {
        var rate = await _unitOfWork.Repository<ShippingRate>().GetByIdAsync(id);
        if (rate == null) return NotFound();

        var model = new AdminRateFormViewModel
        {
            Id = id,
            Name = rate.Name,
            ProviderId = rate.ShippingProviderId,
            Price = rate.BasePrice.ToString("0.00", Polish),
            FreeFrom = rate.FreeShippingThreshold?.ToString("0.00", Polish),
            DaysMin = rate.MinDeliveryDays,
            DaysMax = rate.MaxDeliveryDays,
            Country = rate.CountryCode == Poland ? Poland : null,
            IsActive = rate.IsActive
        };
        await FillAsync(model);
        return View("RateForm", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRate(AdminRateFormViewModel input)
    {
        input.Errors = new();
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) input.Errors["Name"] = _l["AdminRate_NameRequired"];
        if (input.ProviderId == 0) input.Errors["ProviderId"] = _l["AdminRate_CarrierRequired"];

        decimal price = 0;
        if (!TryAmount(input.Price, out price) || price < 0) input.Errors["Price"] = _l["AdminCoupon_AmountInvalid"];

        decimal? freeFrom = null;
        if (!string.IsNullOrWhiteSpace(input.FreeFrom))
        {
            if (TryAmount(input.FreeFrom, out var parsed) && parsed > 0) freeFrom = parsed;
            else input.Errors["FreeFrom"] = _l["AdminCoupon_AmountInvalid"];
        }

        if (input.DaysMin < 0 || input.DaysMax < input.DaysMin) input.Errors["DaysMax"] = _l["AdminRate_DaysInvalid"];

        if (input.Id is int editing && !input.IsActive && await WouldLeaveNoRateAsync(rateId: editing))
            input.Errors["IsActive"] = _l["AdminRate_LastOne"];

        if (input.Errors.Count > 0)
        {
            await FillAsync(input);
            return View("RateForm", input);
        }

        var country = input.Country == Poland ? Poland : null;
        var (success, message) = input.Id is int id
            ? await _shipping.UpdateRateAsync(id, new UpdateShippingRateDto
            {
                ProviderId = input.ProviderId, Zone = name, Country = country, Rate = price, FreeShippingThreshold = freeFrom,
                EstimatedDaysMin = input.DaysMin, EstimatedDaysMax = input.DaysMax, IsActive = input.IsActive
            })
            : Pair(await _shipping.CreateRateAsync(new CreateShippingRateDto
            {
                ProviderId = input.ProviderId, Zone = name, Country = country, Rate = price, FreeShippingThreshold = freeFrom,
                EstimatedDaysMin = input.DaysMin, EstimatedDaysMax = input.DaysMax
            }));

        if (!success)
        {
            _logger.LogWarning("A delivery option could not be saved: {Reason}", message);
            input.Errors["Form"] = _l["AdminRate_SaveFailed"];
            await FillAsync(input);
            return View("RateForm", input);
        }

        TempData["ShippingNotice"] = _l["AdminRate_Saved"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleRate(int id)
    {
        var rate = await _unitOfWork.Repository<ShippingRate>().GetByIdAsync(id);
        if (rate == null) return NotFound();

        if (rate.IsActive && await WouldLeaveNoRateAsync(rateId: id))
        {
            TempData["ShippingError"] = _l["AdminRate_LastOne"];
            return RedirectToAction(nameof(Index));
        }

        await _shipping.ToggleRateStatusAsync(id);
        TempData["ShippingNotice"] = _l[rate.IsActive ? "AdminRate_OffDone" : "AdminRate_OnDone"];
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteRate(int id)
    {
        if (await WouldLeaveNoRateAsync(rateId: id))
        {
            TempData["ShippingError"] = _l["AdminRate_LastOne"];
            return RedirectToAction(nameof(Index));
        }

        var (success, message) = await _shipping.DeleteRateAsync(id);
        if (!success) _logger.LogWarning("A delivery option could not be deleted: {Reason}", message);
        TempData[success ? "ShippingNotice" : "ShippingError"] = _l[success ? "AdminRate_Deleted" : "AdminRate_InUse"];
        return RedirectToAction(nameof(Index));
    }

    // ---------- Carriers ----------

    public async Task<IActionResult> Carriers([FromServices] IShipmentLabelService labels, [FromServices] ICarrierAccess access)
    {
        var carriers = (await _unitOfWork.Repository<ShippingProvider>().GetAllAsync(p => p.ShippingRates, p => p.Shipments))
            .OrderBy(p => p.Priority).ThenBy(p => p.Name).ToList();
        return View(new AdminCarriersViewModel
        {
            Carriers = carriers
                .Select(p => new AdminCarrierRow(p.Id, p.Name, p.IsActive, !string.IsNullOrEmpty(p.TrackingUrlTemplate), p.ShippingRates.Count, p.Shipments.Count))
                .ToList(),
            LabelMode = await labels.ModeAsync(),
            Connected = carriers.Where(p => p.IsActive && labels.Connects(p.Code))
                .Select(p => { var link = access.For(p); return new AdminLabelCarrier(p.Name, link.System, link.Keys); })
                .ToList(),
            RealPayments = access.For(new ShippingProvider { Code = "inpost" }).System == CarrierSystem.Real,
        });
    }

    /// <summary>How labels are made: by hand, by the order's button, or by themselves after payment.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetLabelMode(LabelMode mode, [FromServices] IShipmentLabelService labels)
    {
        if (!Enum.IsDefined(mode)) return RedirectToAction(nameof(Carriers));
        await labels.SetModeAsync(mode, User.Identity?.Name);
        _logger.LogInformation("Carrier labels set to {Mode} by {User}", mode, User.Identity?.Name);
        TempData["ShippingNotice"] = string.Format(_l["AdminLabelMode_Saved"], _l["AdminLabelMode_" + mode]);
        return RedirectToAction(nameof(Carriers));
    }

    public IActionResult CreateCarrier() => View("CarrierForm", new AdminCarrierFormViewModel());

    public async Task<IActionResult> EditCarrier(int id)
    {
        var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(id);
        if (carrier == null) return NotFound();
        return View("CarrierForm", new AdminCarrierFormViewModel { Id = id, Name = carrier.Name, TrackingUrl = carrier.TrackingUrlTemplate });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCarrier(AdminCarrierFormViewModel input)
    {
        input.Errors = new();
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) input.Errors["Name"] = _l["AdminCarrier_NameRequired"];

        var tracking = input.TrackingUrl?.Trim();
        if (!string.IsNullOrEmpty(tracking)
            && (!tracking.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !tracking.Contains("{trackingNumber}")))
            input.Errors["TrackingUrl"] = _l["AdminCarrier_TrackingInvalid"];

        if (input.Errors.Count > 0) return View("CarrierForm", input);

        if (input.Id is int id)
        {
            var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(id);
            if (carrier == null) return NotFound();
            carrier.Name = name;
            carrier.TrackingUrlTemplate = string.IsNullOrEmpty(tracking) ? null : tracking;
            carrier.UpdatedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
        }
        else
        {
            var code = await Slugs.UniqueAsync(Slugs.From(name).Replace('-', '_'),
                candidate => _unitOfWork.Repository<ShippingProvider>().AnyAsync(p => p.Code == candidate));
            var (success, _, _) = await _shipping.CreateProviderAsync(new CreateShippingProviderDto
            {
                Name = name, Code = code, TrackingUrlTemplate = string.IsNullOrEmpty(tracking) ? null : tracking, SupportedCountries = "[\"PL\"]"
            });
            if (!success)
            {
                input.Errors["Name"] = _l["AdminRate_SaveFailed"];
                return View("CarrierForm", input);
            }
        }

        TempData["ShippingNotice"] = _l["AdminCarrier_Saved"];
        return RedirectToAction(nameof(Carriers));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleCarrier(int id)
    {
        var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(id);
        if (carrier == null) return NotFound();

        if (carrier.IsActive && await WouldLeaveNoRateAsync(carrierId: id))
        {
            TempData["ShippingError"] = _l["AdminRate_LastOne"];
            return RedirectToAction(nameof(Carriers));
        }

        await _shipping.ToggleProviderStatusAsync(id);
        TempData["ShippingNotice"] = string.Format(_l[carrier.IsActive ? "AdminCarrier_OffDone" : "AdminCarrier_OnDone"], carrier.Name);
        return RedirectToAction(nameof(Carriers));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCarrier(int id)
    {
        if (await WouldLeaveNoRateAsync(carrierId: id))
        {
            TempData["ShippingError"] = _l["AdminRate_LastOne"];
            return RedirectToAction(nameof(Carriers));
        }

        var (success, message) = await _shipping.DeleteProviderAsync(id);
        if (!success) _logger.LogInformation("A carrier was not deleted: {Reason}", message);
        TempData[success ? "ShippingNotice" : "ShippingError"] = _l[success ? "AdminCarrier_Deleted" : "AdminCarrier_InUse"];
        return RedirectToAction(nameof(Carriers));
    }

    /// <summary>Tries the carrier's connection and says in plain words what came back.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [NotRecorded]   // changes nothing the team needs to see
    public async Task<IActionResult> TestCarrier(int id, [FromServices] ICarrierAccess access)
    {
        var carrier = await _unitOfWork.Repository<ShippingProvider>().GetByIdAsync(id);
        if (carrier == null) return NotFound();

        var outcome = await ProbeAsync(carrier, access);
        TempData[outcome is "works" or "worksTest" or "none" ? "ShippingNotice" : "ShippingError"] = string.Format(_l["AdminCarrier_Test_" + outcome], carrier.Name);
        return RedirectToAction(nameof(Carriers));
    }

    // ---------- helpers ----------

    private static (bool Success, string Message) Pair((bool Success, string Message, int? Id) result) => (result.Success, result.Message);

    private static bool TryAmount(string? text, out decimal amount) =>
        decimal.TryParse(text?.Trim().Replace(" ", string.Empty).Replace('.', ','), NumberStyles.Number, Polish, out amount);

    /// <summary>True when, without this rate or carrier, a shopper in Poland (what checkout asks for) has nothing to pick.</summary>
    private async Task<bool> WouldLeaveNoRateAsync(int? rateId = null, int? carrierId = null)
    {
        var rates = await _unitOfWork.Repository<ShippingRate>().FindAsync(r => r.IsActive, r => r.ShippingProvider);
        return !rates.Any(r => r.ShippingProvider.IsActive && (r.CountryCode == null || r.CountryCode == Poland)
            && r.Id != rateId && r.ShippingProviderId != carrierId);
    }

    private async Task FillAsync(AdminRateFormViewModel model)
    {
        model.Carriers = (await _unitOfWork.Repository<ShippingProvider>().GetAllAsync())
            .OrderBy(p => p.Name).Select(p => new AdminCouponOption(p.Id.ToString(CultureInfo.InvariantCulture), p.Name)).ToList();
    }

    /// <returns>
    /// works (worksTest in the carrier's test system), failed, nokey, notestkey (test payments without test keys) or none (a
    /// carrier without a connection, such as Poczta Polska).
    /// </returns>
    private async Task<string> ProbeAsync(ShippingProvider carrier, ICarrierAccess access)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            if (carrier.Code.StartsWith("inpost", StringComparison.Ordinal))
            {
                // The system labels would come from now: the real one with real payments, the test one with test payments
                var link = access.For(carrier);
                if (link.Carrier == null) return link.Keys == CarrierKeys.TestMissing ? "notestkey" : "nokey";
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", link.Carrier.ApiKey);
                var answer = await client.GetAsync($"{link.Carrier.ApiBaseUrl!.TrimEnd('/')}/v1/organizations/{Uri.EscapeDataString(link.Carrier.ApiAccountNumber!)}");
                return !answer.IsSuccessStatusCode ? "failed" : link.System == CarrierSystem.Test ? "worksTest" : "works";
            }

            if (carrier.Code.StartsWith("dhl", StringComparison.Ordinal))
            {
                var key = _configuration["DHL:ApiKey"];
                var secret = _configuration["DHL:SecretKey"];
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(secret)) return "nokey";
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key}:{secret}")));
                var answer = await client.GetAsync("https://express.api.dhl.com/mydhlapi/test/rates");
                // 400 means the login worked and only the empty question was refused
                return answer.IsSuccessStatusCode || answer.StatusCode == HttpStatusCode.BadRequest ? "works" : "failed";
            }

            return "none";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Carrier {Code} could not be reached", carrier.Code);
            return "failed";
        }
    }
}
