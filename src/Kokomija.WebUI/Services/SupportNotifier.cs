using System.Globalization;
using System.Net;
using Kokomija.Entity;

namespace Kokomija.Services
{
    public interface ISupportNotifier
    {
        /// <summary>A customer wrote: the shop's inbox gets a note with a link to the panel.</summary>
        Task ToShopAsync(SupportTicket ticket, string text);

        /// <summary>Staff answered: the customer gets the reply and a link to the conversation.</summary>
        Task ToCustomerAsync(SupportTicket ticket, string text);

        /// <summary>A guest's message arrived: they get the link that lets them read the answer.</summary>
        Task WelcomeGuestAsync(SupportTicket ticket);

        /// <summary>A public withdrawal arrived: the buyer gets the dated acknowledgement and where to send the parcel.</summary>
        Task WithdrawalReceivedAsync(SupportTicket ticket, string orderNumber, string? returnsTo, string language);
    }

    /// <summary>
    /// The e-mails of a support conversation. A failed e-mail never fails the conversation: the message is saved and
    /// visible, and the link still works, so it's logged and left there.
    /// </summary>
    public class SupportNotifier : ISupportNotifier
    {
        private readonly IEmailService _email;
        private readonly IEmailTemplateService _templates;
        private readonly IShopInquiryService _inquiries;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SupportNotifier> _logger;

        public SupportNotifier(IEmailService email, IEmailTemplateService templates, IShopInquiryService inquiries,
            IConfiguration configuration, ILogger<SupportNotifier> logger)
        {
            _email = email;
            _templates = templates;
            _inquiries = inquiries;
            _configuration = configuration;
            _logger = logger;
        }

        private string BaseUrl => (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');

        public async Task ToShopAsync(SupportTicket ticket, string text)
        {
            var body = await FillAsync("SupportShop", "pl", ticket, text, $"{BaseUrl}/AdminSupport/Ticket/{ticket.Id}");
            await SendAsync(_inquiries.Inbox, $"Nowa wiadomość od klienta: {ticket.Subject}", body, ticket.Id);
        }

        public async Task ToCustomerAsync(SupportTicket ticket, string text)
        {
            var (address, language) = Customer(ticket);
            if (address == null) return;

            var body = await FillAsync("SupportReply", language, ticket, text, LinkFor(ticket));
            await SendAsync(address, language == "en" ? $"Reply from Kokomija: {ticket.Subject}" : $"Odpowiedź Kokomija: {ticket.Subject}", body, ticket.Id);
        }

        public async Task WelcomeGuestAsync(SupportTicket ticket)
        {
            if (string.IsNullOrEmpty(ticket.GuestEmail)) return;
            var body = await FillAsync("SupportWelcome", "pl", ticket, string.Empty, LinkFor(ticket));
            await SendAsync(ticket.GuestEmail, $"Mamy Twoją wiadomość: {ticket.Subject}", body, ticket.Id);
        }

        public async Task WithdrawalReceivedAsync(SupportTicket ticket, string orderNumber, string? returnsTo, string language)
        {
            if (string.IsNullOrEmpty(ticket.GuestEmail)) return;

            var english = language == "en";
            var culture = CultureInfo.GetCultureInfo(english ? "en-US" : "pl-PL");
            var address = string.IsNullOrWhiteSpace(returnsTo)
                ? (english ? "Reply through the link below and we'll send you the address." : "Odpisz przez link poniżej, a podamy adres.")
                : WebUtility.HtmlEncode(returnsTo.Trim()).Replace("\r\n", "<br>").Replace("\n", "<br>");

            var body = (await FillAsync("WithdrawalReceived", english ? "en" : "pl", ticket, string.Empty, LinkFor(ticket)))
                .Replace("{{ORDER}}", WebUtility.HtmlEncode(orderNumber))
                .Replace("{{WHEN}}", ShopClock.ToShopTime(ticket.CreatedAt).ToString("d MMMM yyyy, HH:mm", culture))
                .Replace("{{LASTDAY}}", ReturnWindow.LastDayAfter(ticket.CreatedAt).ToString("d MMMM yyyy", culture))
                .Replace("{{ADDRESS}}", address);
            await SendAsync(ticket.GuestEmail, $"{(english ? "We've received your withdrawal" : "Przyjęliśmy Twoje odstąpienie od umowy")}: {orderNumber}", body, ticket.Id);
        }

        private string LinkFor(SupportTicket ticket) => ticket.UserId != null
            ? $"{BaseUrl}/Support/Ticket/{ticket.Id}"
            : $"{BaseUrl}/Support/Guest/{ticket.AccessToken}";

        private static (string? Address, string Language) Customer(SupportTicket ticket)
        {
            if (ticket.User != null)
                return (ticket.User.Email, (ticket.User.PreferredLanguage ?? "pl").StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "pl");
            return (ticket.GuestEmail, "pl");
        }

        // Everything a customer typed is encoded before it goes into the HTML
        private async Task<string> FillAsync(string template, string language, SupportTicket ticket, string text, string link)
        {
            var html = await _templates.GetLocalizedTemplateAsync(template, language);
            return html
                .Replace("{{SUBJECT}}", WebUtility.HtmlEncode(ticket.Subject))
                .Replace("{{MESSAGE}}", WebUtility.HtmlEncode(text))
                .Replace("{{LINK}}", WebUtility.HtmlEncode(link))
                .Replace("{{YEAR}}", DateTime.UtcNow.Year.ToString());
        }

        private async Task SendAsync(string address, string subject, string body, int ticketId)
        {
            try
            {
                await _email.SendEmailAsync(address, subject, body, null, EmailKinds.Support);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The e-mail for support ticket {TicketId} could not be sent", ticketId);
            }
        }
    }
}
