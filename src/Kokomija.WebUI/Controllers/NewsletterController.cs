using Microsoft.AspNetCore.RateLimiting;
using Kokomija.Models.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Kokomija.Data.Abstract;
using Kokomija.Services;
using Kokomija.Entity;

namespace Kokomija.Controllers
{
    public class NewsletterController : Controller
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEmailService _emailService;
        private readonly ILogger<NewsletterController> _logger;
        private readonly ILocalizationService _localization;

        public NewsletterController(
            IUnitOfWork unitOfWork,
            IEmailService emailService,
            ILogger<NewsletterController> logger,
            ILocalizationService localization)
        {
            _unitOfWork = unitOfWork;
            _emailService = emailService;
            _logger = logger;
            _localization = localization;
        }

        /// <summary>
        /// Confirm newsletter subscription via email link
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> Confirm(string? token, string? email)
        {
            var subscription = string.IsNullOrEmpty(token) || string.IsNullOrEmpty(email)
                ? null
                : await _unitOfWork.Repository<NewsletterSubscription>().FirstOrDefaultAsync(ns => ns.Email == email && ns.ConfirmationToken == token);

            if (subscription == null || subscription.ConfirmationTokenExpiry < DateTime.UtcNow)
            {
                return BadLink();
            }

            subscription.IsActive = true;
            subscription.ConfirmedAt = DateTime.UtcNow;
            subscription.ConfirmationToken = null; // Clear token after use
            if (string.IsNullOrEmpty(subscription.UnsubscribeToken))
            {
                subscription.UnsubscribeToken = Guid.NewGuid().ToString("N");
            }

            await _unitOfWork.SaveChangesAsync();

            await _emailService.SendNewsletterWelcomeAsync(subscription.Email, subscription.UnsubscribeToken, subscription.Language);

            _logger.LogInformation("Newsletter subscription confirmed for {Email}", subscription.Email);

            return View("Result", new NewsletterResultViewModel(_localization["Newsletter_ConfirmedTitle"], _localization["Newsletter_ConfirmedLead"], "ok", "fa-check"));
        }

        /// <summary>
        /// The link in every newsletter e-mail: first what to get (sales, new products, articles), then the way out. The
        /// link only shows the page; mail scanners follow links, so changing anything takes a button press.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> Unsubscribe(string? token)
        {
            var subscription = await FindByUnsubscribeTokenAsync(token);
            if (subscription == null) return BadLink();
            if (!subscription.IsActive) return Unsubscribed();
            return View("Result", new NewsletterResultViewModel(
                _localization["Newsletter_UnsubTitle"],
                string.Format(_localization["Newsletter_UnsubLead"], subscription.Email),
                "info", "fa-envelope", token,
                Topics: new NewsletterTopicsViewModel(subscription.ReceiveDiscountNotifications, subscription.ReceiveNewProductNotifications,
                    subscription.ReceiveArticleNotifications)));
        }

        /// <summary>What the subscriber wants to get. Nothing chosen means leaving the list.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("forms")]
        public async Task<IActionResult> Preferences(string? token, bool discounts, bool products, bool articles)
        {
            var subscription = await FindByUnsubscribeTokenAsync(token);
            if (subscription == null) return BadLink();
            if (!discounts && !products && !articles) return await UnsubscribeConfirmed(token);

            subscription.ReceiveDiscountNotifications = discounts;
            subscription.ReceiveNewProductNotifications = products;
            subscription.ReceiveArticleNotifications = articles;
            await _unitOfWork.SaveChangesAsync();
            TempData["NewsletterNotice"] = (string)_localization["Newsletter_ChooseSaved"];
            return RedirectToAction(nameof(Unsubscribe), new { token });
        }

        /// <summary>The mail program's own "unsubscribe" button (RFC 8058): a POST with no page and no form.</summary>
        [HttpPost]
        [IgnoreAntiforgeryToken]
        [EnableRateLimiting("forms")]
        public async Task<IActionResult> OneClick(string? token)
        {
            var subscription = await FindByUnsubscribeTokenAsync(token);
            if (subscription == null) return BadRequest();
            if (subscription.IsActive)
            {
                subscription.IsActive = false;
                subscription.UnsubscribedAt = DateTime.UtcNow;
                await _unitOfWork.SaveChangesAsync();
                _logger.LogInformation("Newsletter left with the mail program's button: subscription {Id}", subscription.Id);
            }
            return Ok();
        }

        [HttpPost]
        [ActionName("Unsubscribe")]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("forms")]
        public async Task<IActionResult> UnsubscribeConfirmed(string? token)
        {
            var subscription = await FindByUnsubscribeTokenAsync(token);
            if (subscription == null) return BadLink();

            if (subscription.IsActive)
            {
                subscription.IsActive = false;
                subscription.UnsubscribedAt = DateTime.UtcNow;
                await _unitOfWork.SaveChangesAsync();
                _logger.LogInformation("Newsletter unsubscribed for {Email}", subscription.Email);
            }

            return Unsubscribed();
        }

        private async Task<NewsletterSubscription?> FindByUnsubscribeTokenAsync(string? token) =>
            string.IsNullOrEmpty(token)
                ? null
                : await _unitOfWork.Repository<NewsletterSubscription>().FirstOrDefaultAsync(ns => ns.UnsubscribeToken == token);

        private ViewResult Unsubscribed() =>
            View("Result", new NewsletterResultViewModel(_localization["Newsletter_UnsubDoneTitle"], _localization["Newsletter_UnsubDoneLead"], "ok", "fa-check"));

        private ViewResult BadLink() =>
            View("Result", new NewsletterResultViewModel(_localization["Newsletter_BadLinkTitle"], _localization["Newsletter_BadLinkLead"], "error", "fa-link-slash"));

        /// <summary>
        /// Subscribe to newsletter (from footer form)
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [EnableRateLimiting("forms")]
        public async Task<IActionResult> Subscribe(string email)
        {
            if (string.IsNullOrEmpty(email) || !IsValidEmail(email))
            {
                return Json(new { success = false, message = _localization["Newsletter_InvalidEmail"] });
            }

            try
            {
                var existingSubscription = await _unitOfWork.Repository<NewsletterSubscription>()
                    .FirstOrDefaultAsync(ns => ns.Email == email);

                if (existingSubscription != null)
                {
                    // The same answer as a new address, so the form can't show who is on the list
                    if (existingSubscription.IsActive)
                    {
                        return Json(new { success = true, message = _localization["Newsletter_CheckInbox"] });
                    }

                    // Reactivate subscription
                    existingSubscription.ConfirmationToken = Guid.NewGuid().ToString("N");
                    existingSubscription.ConfirmationTokenExpiry = DateTime.UtcNow.AddHours(24);
                    existingSubscription.Source = "Footer";
                    existingSubscription.Language = PageLanguage();
                    await _unitOfWork.SaveChangesAsync();

                    var confirmationUrl = $"{GetBaseUrl()}/Newsletter/Confirm?token={existingSubscription.ConfirmationToken}&email={Uri.EscapeDataString(email)}";
                    await _emailService.SendNewsletterConfirmationAsync(email, confirmationUrl, existingSubscription.Language);

                    return Json(new { success = true, message = _localization["Newsletter_CheckInbox"] });
                }

                // Create new subscription
                var subscription = new NewsletterSubscription
                {
                    Email = email,
                    IsActive = false,
                    SubscribedAt = DateTime.UtcNow,
                    UnsubscribeToken = Guid.NewGuid().ToString("N"),
                    ConfirmationToken = Guid.NewGuid().ToString("N"),
                    ConfirmationTokenExpiry = DateTime.UtcNow.AddHours(24),
                    Source = "Footer",
                    Language = PageLanguage()
                };

                await _unitOfWork.Repository<NewsletterSubscription>().AddAsync(subscription);
                await _unitOfWork.SaveChangesAsync();

                var baseUrl = GetBaseUrl();
                var confirmUrl = $"{baseUrl}/Newsletter/Confirm?token={subscription.ConfirmationToken}&email={Uri.EscapeDataString(email)}";
                await _emailService.SendNewsletterConfirmationAsync(email, confirmUrl, subscription.Language);

                _logger.LogInformation("New newsletter subscription created for {Email}", email);

                return Json(new { success = true, message = _localization["Newsletter_CheckInbox"] });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing newsletter subscription for {Email}", email);
                return Json(new { success = false, message = _localization["Newsletter_Error"] });
            }
        }

        private static string PageLanguage() => NoticeMail.LanguageOf(System.Globalization.CultureInfo.CurrentUICulture.Name);

        private string GetBaseUrl()
        {
            return $"{Request.Scheme}://{Request.Host}";
        }

        private bool IsValidEmail(string email)
        {
            try
            {
                var addr = new System.Net.Mail.MailAddress(email);
                return addr.Address == email;
            }
            catch
            {
                return false;
            }
        }
    }
}
