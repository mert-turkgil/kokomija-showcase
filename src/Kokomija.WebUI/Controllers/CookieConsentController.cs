using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers
{
    public record CookieChoiceRequest(bool Analytics, bool Marketing);
    public record ThemeRequest(string Theme);

    /// <summary>Choices a visitor makes on the page (js/cookie-consent.js, js/theme.js): saved on the device, and on the account if signed in.</summary>
    [Route("api/choices")]
    [ApiController]
    public class CookieConsentController : ControllerBase
    {
        private readonly IUserChoiceService _choices;
        private readonly ICookieConsentService _cookies;

        public CookieConsentController(IUserChoiceService choices, ICookieConsentService cookies)
        {
            _choices = choices;
            _cookies = cookies;
        }

        [HttpPost("cookies")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveCookies(CookieChoiceRequest request)
        {
            // Only what's really on offer: a request can't switch on something the shop doesn't run
            await _choices.SetCookiesAsync(HttpContext, request.Analytics && _cookies.AnalyticsOffered, request.Marketing && _cookies.MarketingOffered);
            return NoContent();
        }

        [HttpPost("theme")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveTheme(ThemeRequest request)
        {
            if (!UserChoiceService.IsTheme(request.Theme)) return BadRequest();
            await _choices.SetThemeAsync(HttpContext, request.Theme);
            return NoContent();
        }
    }
}
