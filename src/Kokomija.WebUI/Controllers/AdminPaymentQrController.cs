using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Payment by QR (roadmap 5.1, 5.2). Staff search for what is being bought, may change the price, and show the code or
/// send the link. Handed over on the spot, the order is already delivered; a wholesale order sent to the buyer asks for an
/// address and joins "to ship". Codes exist only when staff make one.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminPaymentQrController : Controller
{
    private static readonly int[] ValidMinutes = { 30, 120, 1440, 10080, 43200 };
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private readonly IPaymentQrService _qr;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;
    private readonly IEmailService _email;
    private readonly IEmailTemplateService _templates;
    private readonly ILogger<AdminPaymentQrController> _logger;

    public AdminPaymentQrController(IPaymentQrService qr, IUnitOfWork unitOfWork, ILocalizationService localizer, IEmailService email,
        IEmailTemplateService templates, ILogger<AdminPaymentQrController> logger)
    {
        _qr = qr;
        _unitOfWork = unitOfWork;
        _l = localizer;
        _email = email;
        _templates = templates;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        var now = DateTime.UtcNow;
        var all = await _unitOfWork.Repository<PaymentQr>().FindAsync(q => true, q => q.Lines);
        var rows = all.OrderByDescending(q => q.CreatedAt).Take(50)
            .Select(q => new AdminQrRow(q.Id, q.Total, q.Lines.Sum(l => l.Quantity), State(q, now), q.Note, q.CreatedAt, q.OrderId, q.Ships))
            .ToList();
        return View(rows);
    }

    public IActionResult Create() => View(new AdminQrFormViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(AdminQrFormViewModel input)
    {
        var lines = new List<PaymentQrLineRequest>();
        foreach (var (variantId, quantity) in input.Quantities)
        {
            decimal? price = null;
            if (input.Prices.TryGetValue(variantId, out var typed) && !string.IsNullOrWhiteSpace(typed))
            {
                if (!TryAmount(typed, out var parsed) || parsed <= 0) return await RefuseAsync(input, _l["AdminQr_BadPrice"]);
                price = parsed;
            }
            lines.Add(new PaymentQrLineRequest(variantId, quantity, price));
        }

        decimal delivery = 0;
        if (input.Ships && !string.IsNullOrWhiteSpace(input.DeliveryCost) && (!TryAmount(input.DeliveryCost, out delivery) || delivery < 0))
            return await RefuseAsync(input, _l["AdminQr_BadPrice"]);

        var email = input.Email?.Trim();
        if (!string.IsNullOrEmpty(email) && !MailAddress.TryCreate(email, out _))
            return await RefuseAsync(input, _l["AdminQr_BadEmail"]);

        var valid = TimeSpan.FromMinutes(ValidMinutes.Contains(input.ValidMinutes) ? input.ValidMinutes : ValidMinutes[0]);
        var created = await _qr.CreateAsync(new PaymentQrRequest(lines, input.RequireAccount, input.Note, valid,
            User.FindFirstValue(ClaimTypes.NameIdentifier), User.Identity?.Name, colour => SwatchColours.LocalName(colour, _l), input.Ships, delivery));

        if (created.Qr == null)
        {
            return await RefuseAsync(input, created.Problem switch
            {
                PaymentQrProblem.NotEnoughStock => string.Format(_l["AdminQr_NotEnoughStock"], created.Item, created.Available),
                PaymentQrProblem.NotOnSale => _l["AdminQr_NotOnSale"],
                PaymentQrProblem.BadPrice => _l["AdminQr_BadPrice"],
                _ => _l["AdminQr_NothingPicked"]
            });
        }

        if (!string.IsNullOrEmpty(email))
        {
            var sent = await SendLinkAsync(created.Qr, email);
            TempData[sent ? "QrNotice" : "QrError"] = string.Format(_l[sent ? "AdminQr_LinkSent" : "AdminQr_LinkFailed"], email);
        }

        return RedirectToAction(nameof(Show), new { id = created.Qr.Id });
    }

    public async Task<IActionResult> Show(int id)
    {
        var qr = await _qr.FindAsync(id);
        if (qr == null) return NotFound();

        var address = BuyerAddress(qr);
        return View(new AdminQrViewModel
        {
            Id = qr.Id,
            Address = address,
            Svg = QrImages.Svg(address),
            Total = qr.Total,
            DeliveryCost = qr.DeliveryCost,
            Ships = qr.Ships,
            State = State(qr, DateTime.UtcNow),
            ExpiresAt = qr.ExpiresAt,
            RequireAccount = qr.RequireAccount,
            Note = qr.Note,
            OrderId = qr.OrderId,
            Lines = qr.Lines.ToList()
        });
    }

    /// <summary>Asked every few seconds while the code is on screen.</summary>
    [HttpGet]
    public async Task<IActionResult> Status(int id)
    {
        var qr = await _qr.FindAsync(id);
        return qr == null ? NotFound() : Json(new { state = State(qr, DateTime.UtcNow), orderId = qr.OrderId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id)
    {
        var cancelled = await _qr.CancelAsync(id);
        TempData[cancelled ? "QrNotice" : "QrError"] = _l[cancelled ? "AdminQr_Cancelled" : "AdminQr_CancelFailed"].ToString();
        return RedirectToAction(cancelled ? nameof(Index) : nameof(Show), cancelled ? null : new { id });
    }

    // ---------- helpers ----------

    private string BuyerAddress(PaymentQr qr) => Url.Action("Show", "PaymentQr", new { token = qr.Token }, Request.Scheme)!;

    private static string State(PaymentQr qr, DateTime now) => qr.IsExpired(now) ? "expired" : qr.Status;

    private static bool TryAmount(string? text, out decimal amount) =>
        decimal.TryParse(text?.Trim().Replace(" ", string.Empty).Replace('.', ','), NumberStyles.Number, Polish, out amount);

    private async Task<bool> SendLinkAsync(PaymentQr qr, string email)
    {
        try
        {
            var body = (await _templates.GetLocalizedTemplateAsync("PaymentLink", "pl"))
                .Replace("{{Amount}}", WebUtility.HtmlEncode(qr.Total.ToString("C2", Polish)))
                .Replace("{{Link}}", WebUtility.HtmlEncode(BuyerAddress(qr)))
                .Replace("{{ValidUntil}}", WebUtility.HtmlEncode(ShopClock.ToShopTime(qr.ExpiresAt).ToString("d MMMM yyyy, HH:mm", Polish)));
            await _email.SendEmailAsync(email, _l["AdminQr_EmailSubject"], body, null, EmailKinds.PaymentLink);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The payment link for QR {QrId} could not be sent", qr.Id);
            return false;
        }
    }

    // The lines staff already chose stay on the form
    private async Task<IActionResult> RefuseAsync(AdminQrFormViewModel input, string message)
    {
        input.Error = message;
        foreach (var (variantId, quantity) in input.Quantities)
        {
            var variant = await _unitOfWork.ProductVariants.GetByIdAsync(variantId, v => v.Product, v => v.Size!, v => v.Color!);
            if (variant == null) continue;
            var details = string.Join(" · ", new[] { variant.Size?.Name, variant.Color == null ? null : SwatchColours.LocalName(variant.Color, _l) }.Where(s => !string.IsNullOrEmpty(s)));
            input.Items.Add(new AdminQrItem(variantId, variant.Product.Name, details,
                input.Prices.GetValueOrDefault(variantId) ?? variant.Price.ToString("0.00", Polish), variant.StockQuantity, quantity));
        }
        return View(input);
    }
}
