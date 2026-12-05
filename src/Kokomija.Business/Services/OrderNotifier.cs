using System.Globalization;
using System.Net;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    public interface IOrderNotifier
    {
        Task ShippedAsync(Order order, string carrier, string? trackingNumber, string? trackingUrl);
        Task CancelledAsync(Order order);
        Task ReturnReceivedAsync(Order order, IReadOnlyList<string> items, DateTime requestedAtUtc, string? returnsTo);
        Task ReturnUnderWayAsync(Order order, DateTime requestedAtUtc);
        Task ReturnRefundedAsync(Order order, string item, decimal amount, string? message);
        Task ReturnRefusedAsync(Order order, string item, string? message);

        /// <summary>Money given back outside a cancellation or a return (Stripe's Dashboard, the panel's Refund button).</summary>
        Task RefundedAsync(Order order, decimal amount, decimal refundedTotal);
    }

    /// <summary>
    /// Tells the customer what happened to their order, in the account's language. A failed e-mail never undoes the change
    /// that caused it: the order is already shipped or cancelled, so it's logged and left there.
    /// </summary>
    public class OrderNotifier : IOrderNotifier
    {
        private readonly IEmailService _email;
        private readonly IEmailTemplateService _templates;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IConfiguration _configuration;
        private readonly ILogger<OrderNotifier> _logger;

        public OrderNotifier(IEmailService email, IEmailTemplateService templates, IUnitOfWork unitOfWork, IConfiguration configuration, ILogger<OrderNotifier> logger)
        {
            _email = email;
            _templates = templates;
            _unitOfWork = unitOfWork;
            _configuration = configuration;
            _logger = logger;
        }

        public Task ShippedAsync(Order order, string carrier, string? trackingNumber, string? trackingUrl)
        {
            var tracking = string.IsNullOrEmpty(trackingNumber) ? "—" : trackingNumber;
            return SendAsync(order, "OrderShipped", ("Twoje zamówienie jest w drodze", "Your order is on its way"), new Dictionary<string, string>
            {
                ["CARRIER"] = WebUtility.HtmlEncode(carrier),
                ["TRACKING"] = WebUtility.HtmlEncode(tracking),
                ["LINK"] = WebUtility.HtmlEncode(trackingUrl ?? AccountLink(order))
            });
        }

        public Task CancelledAsync(Order order) =>
            SendAsync(order, "OrderCancelled", ("Anulowaliśmy Twoje zamówienie", "We've cancelled your order"), new Dictionary<string, string>
            {
                ["LINK"] = WebUtility.HtmlEncode(AccountLink(order))
            });

        public Task ReturnReceivedAsync(Order order, IReadOnlyList<string> items, DateTime requestedAtUtc, string? returnsTo) =>
            SendAsync(order, "ReturnReceived", ("Przyjęliśmy Twoje odstąpienie od umowy", "We've received your withdrawal"), english => new Dictionary<string, string>
            {
                ["WHEN"] = ShopClock.ToShopTime(requestedAtUtc).ToString("d MMMM yyyy, HH:mm", Culture(english)),
                ["LASTDAY"] = LastDay(requestedAtUtc, english),
                ["ITEMS"] = string.Concat(items.Select(i => $"<li>{WebUtility.HtmlEncode(i)}</li>")),
                ["ADDRESS"] = string.IsNullOrWhiteSpace(returnsTo)
                    ? (english ? "Write to us under My account › Help and we'll send you the address." : "Napisz do nas w Moje konto › Pomoc, a podamy adres.")
                    : WebUtility.HtmlEncode(returnsTo.Trim()).Replace("\r\n", "<br>").Replace("\n", "<br>"),
                ["LINK"] = WebUtility.HtmlEncode(ReturnsLink())
            });

        public Task ReturnUnderWayAsync(Order order, DateTime requestedAtUtc) =>
            SendAsync(order, "ReturnUnderWay", ("Twój zwrot jest w toku", "Your return is under way"), english => new Dictionary<string, string>
            {
                ["LASTDAY"] = LastDay(requestedAtUtc, english),
                ["LINK"] = WebUtility.HtmlEncode(ReturnsLink())
            });

        public Task ReturnRefundedAsync(Order order, string item, decimal amount, string? message) =>
            SendAsync(order, "ReturnRefunded", ("Oddaliśmy pieniądze", "We've refunded you"), english => new Dictionary<string, string>
            {
                ["ITEM"] = WebUtility.HtmlEncode(item),
                ["AMOUNT"] = amount.ToString("C2", CultureInfo.GetCultureInfo("pl-PL")),
                ["MESSAGE"] = Note(message),
                ["LINK"] = WebUtility.HtmlEncode(ReturnsLink())
            });

        public Task ReturnRefusedAsync(Order order, string item, string? message) =>
            SendAsync(order, "ReturnRefused", ("Nie możemy przyjąć zwrotu", "We can't accept your return"), english => new Dictionary<string, string>
            {
                ["ITEM"] = WebUtility.HtmlEncode(item),
                ["MESSAGE"] = Note(message),
                ["LINK"] = WebUtility.HtmlEncode(ReturnsLink())
            });

        public Task RefundedAsync(Order order, decimal amount, decimal refundedTotal) =>
            SendAsync(order, "OrderRefunded", ("Zwróciliśmy pieniądze", "We've refunded your money"), english => new Dictionary<string, string>
            {
                ["AMOUNT"] = amount.ToString("C2", CultureInfo.GetCultureInfo("pl-PL")),
                // After an earlier refund on the same order, the total so far too
                ["SOFAR"] = refundedTotal > amount
                    ? "<p style=\"margin:0 0 16px;font-size:16px;line-height:1.6;\">"
                      + (english ? "Refunded on this order so far: " : "Razem zwrócono za to zamówienie: ")
                      + "<strong>" + refundedTotal.ToString("C2", CultureInfo.GetCultureInfo("pl-PL")) + "</strong></p>"
                    : string.Empty,
                ["LINK"] = WebUtility.HtmlEncode(AccountLink(order))
            });

        private static CultureInfo Culture(bool english) => CultureInfo.GetCultureInfo(english ? "en-US" : "pl-PL");

        private static string LastDay(DateTime requestedAtUtc, bool english) =>
            ReturnWindow.LastDayAfter(requestedAtUtc).ToString("d MMMM yyyy", Culture(english));

        // The staff's own words, set apart from the template's text
        private static string Note(string? message) => string.IsNullOrWhiteSpace(message) ? string.Empty
            : $"<p style=\"margin:0 0 16px;padding:12px 16px;background-color:#F3F6F8;border-radius:8px;font-size:16px;line-height:1.6;\">{WebUtility.HtmlEncode(message.Trim())}</p>";

        private string ReturnsLink() =>
            $"{(_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/')}/Account/Returns";

        private string AccountLink(Order order) =>
            $"{(_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/')}/Account/OrderDetails/{order.Id}";

        private Task SendAsync(Order order, string template, (string Pl, string En) subject, Dictionary<string, string> values) =>
            SendAsync(order, template, subject, _ => values);

        private async Task SendAsync(Order order, string template, (string Pl, string En) subject, Func<bool, Dictionary<string, string>> values)
        {
            if (string.IsNullOrEmpty(order.CustomerEmail)) return;

            try
            {
                var user = string.IsNullOrEmpty(order.UserId) ? null : await _unitOfWork.Repository<ApplicationUser>().FirstOrDefaultAsync(u => u.Id == order.UserId);
                var english = user?.PreferredLanguage?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;

                var html = (await _templates.GetLocalizedTemplateAsync(template, english ? "en" : "pl"))
                    .Replace("{{ORDER}}", WebUtility.HtmlEncode(order.OrderNumber))
                    .Replace("{{YEAR}}", DateTime.UtcNow.Year.ToString());
                foreach (var (name, value) in values(english))
                    html = html.Replace("{{" + name + "}}", value);

                await _email.SendEmailAsync(order.CustomerEmail, $"{(english ? subject.En : subject.Pl)}: {order.OrderNumber}", html, null, EmailKinds.OrderNotice);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The {Template} e-mail for order {OrderNumber} could not be sent", template, order.OrderNumber);
            }
        }
    }
}
