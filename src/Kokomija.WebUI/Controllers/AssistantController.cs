using Microsoft.AspNetCore.RateLimiting;
using System.Globalization;
using Kokomija.Models.ViewModels.Assistant;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers
{
    /// <summary>
    /// The shop assistant's one server call: a wholesale quote request, delivered to the shop inbox. Everything
    /// else the assistant says comes from the page (AssistantViewComponent).
    /// </summary>
    public class AssistantController : Controller
    {
        private readonly IShopInquiryService _inquiries;
        private readonly ITurnstileService _turnstile;
        private readonly ILocalizationService _localization;

        public AssistantController(
            IShopInquiryService inquiries,
            ITurnstileService turnstile,
            ILocalizationService localization)
        {
            _inquiries = inquiries;
            _turnstile = turnstile;
            _localization = localization;
        }

        [HttpPost("assistant/quote")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("forms")]
        public async Task<IActionResult> Quote([FromBody] QuoteRequestModel? request)
        {
            // A filled honeypot is a bot: answer as if it worked and send nothing
            if (!string.IsNullOrEmpty(request?.Website))
                return Json(new { success = true, message = string.Format(_localization["Assistant_QuoteSent"], request.Email) });

            if (request == null || !ModelState.IsValid)
                return BadRequest(new { success = false, message = _localization["Assistant_QuoteInvalid"] });

            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

            if (!await _turnstile.PassesAsync(request.TurnstileToken, ip))
                return BadRequest(new { success = false, retry = true, message = _localization["Assistant_QuoteBotCheck"] });

            var quote = new QuoteInquiry(
                request.Products, request.Quantity, request.Company, request.Nip,
                request.Email.Trim(), request.Phone, request.Message);
            var outcome = await _inquiries.SendQuoteAsync(quote, ip, Request.Headers.Referer.ToString(),
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

            var inbox = _inquiries.Inbox;
            return outcome switch
            {
                InquiryOutcome.Sent => Json(new { success = true, message = string.Format(_localization["Assistant_QuoteSent"], quote.Email) }),
                InquiryOutcome.Throttled => StatusCode(StatusCodes.Status429TooManyRequests,
                    new { success = false, message = string.Format(_localization["Assistant_QuoteThrottled"], inbox) }),
                _ => StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { success = false, message = string.Format(_localization["Assistant_QuoteFailed"], inbox) })
            };
        }
    }
}
