using System.Globalization;
using Kokomija.Models.ViewModels;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Kokomija.Controllers;

/// <summary>
/// The public withdrawal function, for a buyer who has no account or can't sign in: the details, a separate confirm step, an
/// acknowledgement. The answer is the same whether or not the order exists, so the form can't be used to look orders up.
/// </summary>
public class WithdrawalController : Controller
{
    private const string SentTo = "WithdrawalEmail";

    private readonly ILocalizationService _l;

    public WithdrawalController(ILocalizationService localizer) => _l = localizer;

    public IActionResult Index() => View(new WithdrawalViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Review(WithdrawalViewModel model) => ModelState.IsValid ? View(model) : View(nameof(Index), model);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Edit(WithdrawalViewModel model) => View(nameof(Index), model);

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    public async Task<IActionResult> Confirm(WithdrawalViewModel model, [FromServices] ITurnstileService turnstile, [FromServices] IWithdrawalService withdrawals)
    {
        if (!ModelState.IsValid) return View(nameof(Index), model);

        // A bot sees the usual thank-you, and nothing is sent
        if (!Request.HitBotTrap())
        {
            if (!await turnstile.PassesAsync(Request.Form["cf-turnstile-response"], HttpContext.Connection.RemoteIpAddress?.ToString()))
            {
                ModelState.AddModelError(string.Empty, _l["Register_CaptchaFailed"]);
                return View(nameof(Review), model);
            }

            await withdrawals.SubmitAsync(new WithdrawalForm(model.Name, model.OrderNumber, model.Email, model.Items), CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        }

        TempData[SentTo] = model.Email;
        return RedirectToAction(nameof(Done));
    }

    public IActionResult Done() => TempData[SentTo] is string email ? View((object)email) : RedirectToAction(nameof(Index));
}
