using System.Globalization;
using System.Net;
using System.Text;
using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>
    /// The order confirmation e-mail: the contract confirmed on a durable medium, as Polish consumer law expects.
    /// Sent once per order by whichever path created it (OrderFulfillmentService's Created outcome, from the Stripe
    /// webhook or the success page), with the real subtotal, delivery, VAT and discount. Never throws: a mail
    /// problem must not undo a paid order.
    /// </summary>
    public interface IOrderConfirmationSender
    {
        Task SendAsync(Order order, string languageCode);
    }

    public class OrderConfirmationSender : IOrderConfirmationSender
    {
        private readonly IEmailService _email;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IConfiguration _configuration;
        private readonly ILogger<OrderConfirmationSender> _logger;

        public OrderConfirmationSender(IEmailService email, IUnitOfWork unitOfWork, IConfiguration configuration, ILogger<OrderConfirmationSender> logger)
        {
            _email = email;
            _unitOfWork = unitOfWork;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task SendAsync(Order order, string languageCode)
        {
            await TellShopAsync(order);

            if (string.IsNullOrWhiteSpace(order.CustomerEmail))
            {
                _logger.LogWarning("Order {OrderNumber} has no e-mail address; no confirmation sent", order.OrderNumber);
                return;
            }

            try
            {
                var polish = languageCode.StartsWith("pl", StringComparison.OrdinalIgnoreCase);
                var culture = CultureInfo.GetCultureInfo(polish ? "pl-PL" : "en-US");
                string Money(decimal value) => value.ToString("N2", culture) + " zł";
                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');

                var items = await _unitOfWork.Repository<OrderItem>().FindAsync(i => i.OrderId == order.Id);
                var rows = new StringBuilder();
                foreach (var item in items)
                {
                    var details = string.Join(" · ", new[] { item.Size, item.Color }.Where(v => !string.IsNullOrWhiteSpace(v)));
                    rows.Append("<tr><td style=\"padding:10px 0;border-bottom:1px solid #e2e8f0;color:#1e293b;font-size:14px;\">")
                        .Append(WebUtility.HtmlEncode(item.ProductName));
                    if (details.Length > 0)
                        rows.Append("<br><span style=\"color:#64748b;font-size:13px;\">").Append(WebUtility.HtmlEncode(details)).Append("</span>");
                    rows.Append("</td><td style=\"padding:10px 0;border-bottom:1px solid #e2e8f0;color:#64748b;font-size:14px;text-align:center;\">×")
                        .Append(item.Quantity)
                        .Append("</td><td style=\"padding:10px 0;border-bottom:1px solid #e2e8f0;color:#1e293b;font-size:14px;text-align:right;white-space:nowrap;\">")
                        .Append(Money(item.TotalPrice))
                        .Append("</td></tr>");
                }

                var address = string.Join("<br>", new[]
                {
                    order.CustomerName,
                    order.ShippingAddress,
                    string.Join(" ", new[] { order.ShippingPostalCode, order.ShippingCity }.Where(v => !string.IsNullOrWhiteSpace(v))),
                    order.ShippingCountry,
                }.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => WebUtility.HtmlEncode(v)));

                await _email.SendOrderConfirmationAsync(order.CustomerEmail, new OrderEmailData
                {
                    OrderNumber = order.OrderNumber,
                    OrderDate = order.CreatedAt.ToLocalTime().ToString("d MMMM yyyy, HH:mm", culture),
                    Subtotal = order.SubtotalAmount,
                    ShippingCost = order.ShippingCost,
                    TaxAmount = order.TaxAmount,
                    DiscountAmount = order.DiscountAmount,
                    TotalAmount = order.TotalAmount,
                    MoneyCulture = culture,
                    ShippingAddress = address,
                    OrderItemsHtml = $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\">{rows}</table>",
                    TrackOrderUrl = $"{baseUrl}/Account/OrderDetails/{order.Id}",
                    WebsiteUrl = baseUrl,
                    PrivacyUrl = polish ? $"{baseUrl}/pl/polityka-prywatnosci" : $"{baseUrl}/en/privacy-policy",
                    ContactUrl = polish ? $"{baseUrl}/pl/kontakt" : $"{baseUrl}/en/contact",
                    ContactEmail = _configuration["Email:AdminEmail"] is { Length: > 0 } inbox ? inbox : "kontakt@kokomija.com",
                }, polish ? "pl" : "en");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Order confirmation for {OrderNumber} could not be prepared", order.OrderNumber);
            }
        }

        /// <summary>
        /// "Nowe zamówienie do spakowania": the shop's inbox (<c>Email:AdminEmail</c>, else kontakt@kokomija.com) hears of every paid
        /// order it has to pack, in Polish, with a button to the order in the panel; a reply goes to the customer. A sale handed over at
        /// the stall (an order created delivered) needs no word. Like the confirmation, it never throws.
        /// </summary>
        private async Task TellShopAsync(Order order)
        {
            if (order.OrderStatus == "delivered") return;
            try
            {
                var polish = CultureInfo.GetCultureInfo("pl-PL");
                string Money(decimal value) => value.ToString("N2", polish) + " zł";
                string Html(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
                var inbox = _configuration["Email:AdminEmail"] is { Length: > 0 } address ? address : "kontakt@kokomija.com";

                var rows = new StringBuilder();
                foreach (var item in await _unitOfWork.Repository<OrderItem>().FindAsync(i => i.OrderId == order.Id))
                {
                    var details = string.Join(" · ", new[] { item.Size, item.Color }.Where(v => !string.IsNullOrWhiteSpace(v)));
                    rows.Append("<tr><td style=\"padding:8px 0;border-bottom:1px solid #e2e8f0;font-size:15px;\"><strong>")
                        .Append(Html(item.ProductName)).Append("</strong>");
                    if (details.Length > 0) rows.Append("<br><span style=\"color:#52616C;font-size:14px;\">").Append(Html(details)).Append("</span>");
                    rows.Append("</td><td style=\"padding:8px 0;border-bottom:1px solid #e2e8f0;font-size:15px;text-align:right;white-space:nowrap;\">×")
                        .Append(item.Quantity).Append("</td></tr>");
                }

                var delivery = string.Join("<br>", new[]
                {
                    order.ShippingMethod,
                    order.ShippingAddress,
                    string.Join(" ", new[] { order.ShippingPostalCode, order.ShippingCity }.Where(v => !string.IsNullOrWhiteSpace(v))),
                    order.ShippingCountry,
                }.Where(v => !string.IsNullOrWhiteSpace(v)).Select(Html));
                var customer = string.Join("<br>", new[] { order.CustomerName, order.CustomerEmail, order.CustomerPhone }
                    .Where(v => !string.IsNullOrWhiteSpace(v)).Select(Html));

                var html = (await _email.LoadEmailTemplate("NewOrderShop_PL"))
                    .Replace("{{ORDER}}", Html(order.OrderNumber))
                    .Replace("{{WHEN}}", ShopClock.ToShopTime(order.CreatedAt).ToString("d MMMM yyyy, HH:mm", polish))
                    .Replace("{{TOTAL}}", Money(order.TotalAmount))
                    .Replace("{{ITEMS}}", rows.ToString())
                    .Replace("{{DELIVERY}}", delivery.Length > 0 ? delivery : "—")
                    .Replace("{{CUSTOMER}}", customer.Length > 0 ? customer : "—")
                    .Replace("{{LINK}}", Html($"{baseUrl}/AdminOrders/Details/{order.Id}"))
                    .Replace("{{YEAR}}", DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture));

                await _email.SendEmailAsync(inbox, $"Nowe zamówienie {order.OrderNumber}: {Money(order.TotalAmount)}", html,
                    string.IsNullOrWhiteSpace(order.CustomerEmail) ? null : order.CustomerEmail, EmailKinds.ShopOrder);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The shop's new-order e-mail for {OrderNumber} could not be sent", order.OrderNumber);
            }
        }
    }
}
