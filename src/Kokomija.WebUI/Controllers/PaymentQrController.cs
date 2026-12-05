using Microsoft.AspNetCore.RateLimiting;
using System.Globalization;
using System.Security.Claims;
using Kokomija.Models.ViewModels;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// What a buyer sees after scanning: the list and the total, then Stripe. Anyone holding the code may pay, unless staff
/// asked for an account. The webhook creates the order; the return page does the same if the buyer gets there first.
/// </summary>
[AllowAnonymous]
[Route("q")]
public class PaymentQrController : Controller
{
    private readonly IPaymentQrService _qr;
    private readonly IStripeService _stripe;
    private readonly IOrderFulfillmentService _fulfillment;
    private readonly IOrderConfirmationSender _confirmation;
    private readonly ILogger<PaymentQrController> _logger;

    public PaymentQrController(IPaymentQrService qr, IStripeService stripe, IOrderFulfillmentService fulfillment,
        IOrderConfirmationSender confirmation, ILogger<PaymentQrController> logger)
    {
        _qr = qr;
        _stripe = stripe;
        _fulfillment = fulfillment;
        _confirmation = confirmation;
        _logger = logger;
    }

    [HttpGet("{token}")]
    public async Task<IActionResult> Show(string token)
    {
        var qr = await _qr.FindByTokenAsync(token);
        if (qr == null) return NotFound();

        var state = qr.Status == Entity.PaymentQr.Paid ? "paid"
            : qr.Status == Entity.PaymentQr.Cancelled || qr.IsExpired(DateTime.UtcNow) ? "closed"
            : "open";

        return View(new PaymentQrViewModel(token, state, qr.Total, qr.DeliveryCost, qr.Ships, qr.RequireAccount && User.Identity?.IsAuthenticated != true,
            qr.Lines.Select(l => new PaymentQrViewLine(l.ProductName, l.Details, l.Quantity, l.UnitPrice)).ToList()));
    }

    [HttpPost("{token}/pay")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("checkout")]
    public async Task<IActionResult> Pay(string token)
    {
        var qr = await _qr.FindByTokenAsync(token);
        if (qr == null) return NotFound();

        if (qr.RequireAccount && User.Identity?.IsAuthenticated != true)
            return RedirectToAction("Login", "Account", new { returnUrl = Url.Action(nameof(Show), new { token }) });

        try
        {
            var origin = $"{Request.Scheme}://{Request.Host}";
            var start = await _qr.StartAsync(token, User.FindFirstValue(ClaimTypes.NameIdentifier), User.FindFirstValue(ClaimTypes.Email),
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName,
                $"{origin}/q/{token}/done?session_id={{CHECKOUT_SESSION_ID}}", $"{origin}/q/{token}");

            return start.Outcome == PaymentQrStartOutcome.Redirect && start.Url != null
                ? Redirect(start.Url)
                : RedirectToAction(nameof(Show), new { token });
        }
        catch (Stripe.StripeException ex)
        {
            _logger.LogError(ex, "The payment for QR {Token}... could not start", token[..Math.Min(6, token.Length)]);
            TempData["QrError"] = true;
            return RedirectToAction(nameof(Show), new { token });
        }
    }

    /// <summary>Stripe sends the buyer back here. The session must belong to this code.</summary>
    [HttpGet("{token}/done")]
    public async Task<IActionResult> Done(string token, string session_id)
    {
        try
        {
            var session = await _stripe.GetCheckoutSessionAsync(session_id);
            if (session.Metadata?.GetValueOrDefault(PaymentQrMetadata.Token) == token)
            {
                var result = await _fulfillment.FulfillAsync(session);
                if (result.Outcome == FulfillmentOutcome.Created && result.Order != null)
                    await _confirmation.SendAsync(result.Order, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            }
        }
        catch (Stripe.StripeException ex)
        {
            // The webhook still creates the order; the page below shows what is known
            _logger.LogWarning(ex, "Session for QR {Token}... could not be read on return", token[..Math.Min(6, token.Length)]);
        }
        return RedirectToAction(nameof(Show), new { token });
    }
}
