using Microsoft.AspNetCore.RateLimiting;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;
using Stripe;

namespace Kokomija.Controllers
{
    /// <summary>
    /// Stripe's webhook. It checks Stripe's signature and hands the event to <see cref="IStripeEventProcessor"/>, which
    /// records it and runs it once. Stripe retries anything that isn't a 2xx: a failed event answers 500, so it comes
    /// back; one already running answers 409.
    /// </summary>
    [Route("api/[controller]")]
    [ApiController]
    public class StripeWebhookController : ControllerBase
    {
        private readonly IStripeEventProcessor _processor;
        private readonly ILogger<StripeWebhookController> _logger;
        private readonly IConfiguration _configuration;

        public StripeWebhookController(IStripeEventProcessor processor, ILogger<StripeWebhookController> logger, IConfiguration configuration)
        {
            _processor = processor;
            _logger = logger;
            _configuration = configuration;
        }

        [HttpPost]
        [EnableRateLimiting("webhook")]
        [IgnoreAntiforgeryToken]  // Stripe signs this instead
        public async Task<IActionResult> HandleWebhook()
        {
            var json = await new StreamReader(HttpContext.Request.Body).ReadToEndAsync();
            var stripeSignature = Request.Headers["Stripe-Signature"].ToString();
            var webhookSecret = _configuration["Stripe:WebhookSecret"];

            if (string.IsNullOrEmpty(webhookSecret))
            {
                _logger.LogError("Stripe webhook secret not configured");
                return BadRequest("Webhook secret not configured");
            }

            Event stripeEvent;
            try
            {
                stripeEvent = EventUtility.ConstructEvent(json, stripeSignature, webhookSecret);
            }
            catch (StripeException ex)
            {
                _logger.LogError(ex, "Stripe webhook signature verification failed");
                return BadRequest("Invalid signature");
            }

            var result = await _processor.ProcessAsync(stripeEvent, StripeEventRules.Hash(json));
            return result.Outcome switch
            {
                StripeEventOutcome.Failed => StatusCode(500, "Webhook processing error"),
                StripeEventOutcome.InProgress => Conflict(),
                _ => Ok()
            };
        }
    }
}
