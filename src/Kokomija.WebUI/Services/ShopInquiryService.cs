using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Services
{
    /// <summary>A wholesale quote request collected by the shop assistant.</summary>
    public record QuoteInquiry(string Products, string Quantity, string Company, string? Nip, string Email, string? Phone, string? Message);

    /// <summary>A message from the contact form.</summary>
    public record ContactInquiry(string Name, string Email, string? Phone, string Subject, string Message);

    public enum InquiryOutcome
    {
        Sent,
        Throttled,
        Failed
    }

    /// <summary>
    /// Delivers shoppers' messages (the contact form and the assistant's quote requests) to the shop's inbox
    /// (<c>Email:AdminEmail</c>) with Reply-To set to the shopper, so staff answer with one click. Each address
    /// may send a few messages an hour; more are refused so the inbox can't be flooded.
    /// </summary>
    public interface IShopInquiryService
    {
        /// <summary>The shop's address for shoppers to write to (<c>Email:AdminEmail</c>, else kontakt@kokomija.com).</summary>
        string Inbox { get; }

        Task<InquiryOutcome> SendQuoteAsync(QuoteInquiry quote, string? ipAddress, string? pageUrl, string language);
        Task<InquiryOutcome> SendContactAsync(ContactInquiry contact, string? ipAddress, string language);
    }

    public class ShopInquiryService : IShopInquiryService
    {
        private const int MaxPerHour = 5;
        private const string FallbackInbox = "kontakt@kokomija.com";

        private readonly IEmailService _emailService;
        private readonly IEmailTemplateService _templates;
        private readonly IMemoryCache _cache;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ShopInquiryService> _logger;

        public ShopInquiryService(
            IEmailService emailService,
            IEmailTemplateService templates,
            IMemoryCache cache,
            IConfiguration configuration,
            ILogger<ShopInquiryService> logger)
        {
            _emailService = emailService;
            _templates = templates;
            _cache = cache;
            _configuration = configuration;
            _logger = logger;
        }

        public string Inbox => _configuration["Email:AdminEmail"] is { Length: > 0 } address ? address : FallbackInbox;

        public async Task<InquiryOutcome> SendQuoteAsync(QuoteInquiry quote, string? ipAddress, string? pageUrl, string language)
        {
            if (!TryReserve(ipAddress))
                return InquiryOutcome.Throttled;

            // Staff read these in Polish whatever the shopper's language
            var body = Fill(await _templates.GetLocalizedTemplateAsync("QuoteRequest", "pl"), new Dictionary<string, string?>
            {
                ["COMPANY"] = quote.Company,
                ["NIP"] = quote.Nip,
                ["EMAIL"] = quote.Email,
                ["PHONE"] = quote.Phone,
                ["PRODUCTS"] = quote.Products,
                ["QUANTITY"] = quote.Quantity,
                ["MESSAGE"] = quote.Message,
                ["LANGUAGE"] = language.ToUpperInvariant(),
                ["PAGE"] = pageUrl,
                ["DATE"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'")
            });

            return await DeliverAsync($"Zapytanie hurtowe: {quote.Company}", body, quote.Email, "quote");
        }

        public async Task<InquiryOutcome> SendContactAsync(ContactInquiry contact, string? ipAddress, string language)
        {
            if (!TryReserve(ipAddress))
                return InquiryOutcome.Throttled;

            var body = Fill(await _templates.GetLocalizedTemplateAsync("ContactMessage", "pl"), new Dictionary<string, string?>
            {
                ["NAME"] = contact.Name,
                ["EMAIL"] = contact.Email,
                ["PHONE"] = contact.Phone,
                ["SUBJECT"] = contact.Subject,
                ["MESSAGE"] = contact.Message,
                ["LANGUAGE"] = language.ToUpperInvariant(),
                ["DATE"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'")
            });

            return await DeliverAsync($"Wiadomość ze strony: {contact.Subject}", body, contact.Email, "contact");
        }

        private async Task<InquiryOutcome> DeliverAsync(string subject, string body, string replyTo, string kind)
        {
            try
            {
                // Subjects are plain text; strip line breaks a shopper could type into a field
                await _emailService.SendEmailAsync(Inbox, subject.ReplaceLineEndings(" "), body, replyTo, EmailKinds.ShopInquiry);
                _logger.LogInformation("Shop inquiry ({Kind}) sent to the shop inbox", kind);
                return InquiryOutcome.Sent;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Shop inquiry ({Kind}) could not be sent", kind);
                return InquiryOutcome.Failed;
            }
        }

        // A few messages per address per hour; the window starts with the first one
        private bool TryReserve(string? ipAddress)
        {
            var key = $"shop-inquiry:{ipAddress ?? "unknown"}";
            var count = _cache.GetOrCreate(key, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
                return new StrongBox<int>(0);
            })!;

            if (Interlocked.Increment(ref count.Value) > MaxPerHour)
            {
                _logger.LogWarning("Shop inquiry refused: more than {Max} an hour from one address", MaxPerHour);
                return false;
            }
            return true;
        }

        // Every value is HTML-encoded; an empty optional field shows a dash
        private static string Fill(string template, IReadOnlyDictionary<string, string?> values)
        {
            foreach (var (name, value) in values)
            {
                var text = string.IsNullOrWhiteSpace(value) ? "—" : WebUtility.HtmlEncode(value.Trim()).ReplaceLineEndings("<br>");
                template = template.Replace("{{" + name + "}}", text);
            }
            return template;
        }
    }
}
