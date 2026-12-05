using System.Net;
using System.Net.Mail;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>
    /// Email service interface for sending emails via SMTP
    /// </summary>
    public interface IEmailService
    {
        Task SendEmailAsync(string to, string subject, string body, bool isHtml = true);
        Task SendEmailAsync(string to, string subject, string body, string? replyTo, bool isHtml = true);
        Task SendEmailAsync(string to, string subject, string body, SmtpProviderType provider, bool isHtml = true);
        /// <summary>As the others, with what the e-mail is for the log (<see cref="EmailKinds"/>).</summary>
        Task SendEmailAsync(string to, string subject, string body, string? replyTo, string kind, bool isHtml = true);

        /// <summary>
        /// A message the person chose to get (newsletter, wishlist alerts). It carries the List-Unsubscribe headers mail
        /// programs show as their own "unsubscribe" button; <paramref name="oneClickUrl"/> must take a POST without a form.
        /// </summary>
        Task SendMarketingAsync(string to, string subject, string body, string kind, string oneClickUrl);

        /// <summary>Sends a failed message from the e-mail log again, as a new row; the failed one is marked resent.</summary>
        Task<EmailResend> ResendAsync(int logId);
        Task<bool> SendOrderConfirmationAsync(string to, OrderEmailData orderData);
        Task<bool> SendOrderConfirmationAsync(string to, OrderEmailData orderData, string languageCode);
        Task<string> LoadEmailTemplate(string templateName);
        
        // Return Request emails
        Task SendNewReturnRequestNotificationToAdminsAsync(int returnRequestId);
        
        // ---------- To the developer (Developer:Email, else RootUser:Email): English, the notice layout, the developer's SMTP ----------

        /// <summary>A message for the developer in the shop's notice layout (Notice_EN). False when there is no address or it failed.</summary>
        Task<bool> SendDeveloperNoticeAsync(string subject, NoticeMail mail);

        /// <summary>Something the developer must look at (the SMTP settings changed). <paramref name="message"/> is plain text, one line each.</summary>
        Task SendDeveloperAlertAsync(string subject, string message);
        
        // Account management emails
        Task SendPasswordResetAsync(string email, string resetUrl);
        Task SendStaffSignInCodeAsync(string email, string code, string languageCode);
        Task SendPasswordResetAsync(string email, string resetUrl, string languageCode);
        Task SendEmailVerificationAsync(string email, string verificationUrl, string languageCode);
        Task SendPayoutFailureNotificationAsync(string payoutId, string errorMessage);
        Task SendPayoutSuccessNotificationAsync(string payoutId, decimal amount);
        
        // Newsletter emails
        /// <param name="language">"pl" or "en"; the request's language when left out.</param>
        Task SendNewsletterConfirmationAsync(string email, string confirmationUrl, string? language = null);
        Task SendNewsletterWelcomeAsync(string email, string unsubscribeToken, string? language = null);
        
        // Health check
    }

    /// <summary>How sending a logged message again ended.</summary>
    public record EmailResend(bool Sent, bool Found, string? Error)
    {
        public static readonly EmailResend Missing = new(false, false, null);
    }

    /// <summary>
    /// Order email data for template
    /// </summary>
    public class OrderEmailData
    {
        public string OrderNumber { get; set; } = string.Empty;
        public string OrderDate { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public decimal Subtotal { get; set; }
        public decimal ShippingCost { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal DiscountAmount { get; set; }
        public System.Globalization.CultureInfo? MoneyCulture { get; set; }
        public string ContactEmail { get; set; } = "kontakt@kokomija.com";
        public string ShippingAddress { get; set; } = string.Empty;
        public string OrderItemsHtml { get; set; } = string.Empty;
        public string TrackOrderUrl { get; set; } = string.Empty;
        public string WebsiteUrl { get; set; } = string.Empty;
        public string PrivacyUrl { get; set; } = string.Empty;
        public string ContactUrl { get; set; } = string.Empty;
    }

    /// <summary>
    /// SMTP Email Service implementation
    /// Configured via appsettings.json (Development/Production)
    /// </summary>
    public class EmailService : IEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<EmailService> _logger;
        private readonly IHostEnvironment _environment;
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<ApplicationUser> _users;
        private readonly ILocalizationService _localization;
        private readonly IEmailLogBook _log;

        // What the e-mail being sent is, for the log. A named method (order confirmation, password reset…) sets it once
        // around its sends, and it flows to the send underneath without passing it through every call.
        private static readonly AsyncLocal<string?> CurrentKind = new();

        public EmailService(IConfiguration configuration, ILogger<EmailService> logger, IHostEnvironment environment, IUnitOfWork unitOfWork,
            UserManager<ApplicationUser> users, ILocalizationService localization, IEmailLogBook log)
        {
            _log = log;
            _configuration = configuration;
            _logger = logger;
            _environment = environment;
            _unitOfWork = unitOfWork;
            _users = users;
            _localization = localization;
        }

        public Task SendEmailAsync(string to, string subject, string body, bool isHtml = true) =>
            DeliverAsync(to, subject, body, isHtml, null, SmtpProviderType.Customer, null);

        public Task SendEmailAsync(string to, string subject, string body, string? replyTo, bool isHtml = true) =>
            DeliverAsync(to, subject, body, isHtml, replyTo, SmtpProviderType.Customer, null);

        public Task SendEmailAsync(string to, string subject, string body, SmtpProviderType provider, bool isHtml = true) =>
            DeliverAsync(to, subject, body, isHtml, null, provider, null);

        public Task SendEmailAsync(string to, string subject, string body, string? replyTo, string kind, bool isHtml = true) =>
            DeliverAsync(to, subject, body, isHtml, replyTo, SmtpProviderType.Customer, kind);

        public Task SendMarketingAsync(string to, string subject, string body, string kind, string oneClickUrl) =>
            DeliverAsync(to, subject, body, true, null, SmtpProviderType.Customer, kind, oneClickUrl);

        public async Task<EmailResend> ResendAsync(int logId)
        {
            var failed = await _log.ResendableAsync(logId);
            if (failed == null)
                return EmailResend.Missing;

            // Marked first: the failure is history now, whether the new try goes through or becomes its own failed row
            await _log.MarkResentAsync(failed.Id);
            try
            {
                await DeliverAsync(failed.Recipient, failed.Subject, failed.Body!, failed.IsHtml, failed.ReplyTo,
                    failed.Developer ? SmtpProviderType.Developer : SmtpProviderType.Customer, failed.Kind);
                return new EmailResend(true, true, null);
            }
            catch (Exception ex)
            {
                return new EmailResend(false, true, EmailKinds.Describe(ex));
            }
        }

        // Every e-mail leaves here: the log row is written first (without the message), then the server is asked, then
        // the row says how it went. A failure is logged with a copy for sending again (never for a sign-in link) and
        // thrown to the caller, as before.
        private async Task DeliverAsync(string to, string subject, string body, bool isHtml, string? replyTo, SmtpProviderType provider, string? kind,
            string? oneClickUrl = null)
        {
            kind ??= CurrentKind.Value;
            var logId = await _log.StartAsync(new EmailLog
            {
                Kind = kind,
                Recipient = to,
                Subject = subject,
                ReplyTo = replyTo,
                Developer = provider == SmtpProviderType.Developer,
                IsHtml = isHtml
            });

            try
            {
                var smtpSettings = GetSmtpSettings(provider);

                using var client = new SmtpClient(smtpSettings.Host, smtpSettings.Port)
                {
                    EnableSsl = smtpSettings.EnableSsl,
                    Credentials = new NetworkCredential(smtpSettings.Username, smtpSettings.Password),
                    Timeout = smtpSettings.Timeout
                };

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(smtpSettings.FromEmail, smtpSettings.FromName),
                    Subject = subject,
                    Body = body,
                    IsBodyHtml = isHtml
                };

                mailMessage.To.Add(to);
                if (!string.IsNullOrEmpty(replyTo))
                {
                    mailMessage.ReplyToList.Add(replyTo);
                }
                if (!string.IsNullOrEmpty(oneClickUrl))
                {
                    // RFC 8058: the mail program's own "unsubscribe" posts here, no page and no sign-in
                    mailMessage.Headers.Add("List-Unsubscribe", $"<{oneClickUrl}>");
                    mailMessage.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
                }

                await client.SendMailAsync(mailMessage);
                await _log.SentAsync(logId);

                _logger.LogInformation("Email sent via {Provider} to {Email} with subject: {Subject}", provider, to, subject);
            }
            catch (Exception ex)
            {
                await _log.FailedAsync(logId, EmailKinds.Describe(ex), body);
                _logger.LogError(ex, "Failed to send email via {Provider} to {Email} with subject: {Subject}", provider, to, subject);
                throw;
            }
        }

        // Names the e-mail being sent until the returned scope is disposed
        private static KindScope Kind(string kind) => new(kind);

        private sealed class KindScope : IDisposable
        {
            private readonly string? _previous;

            public KindScope(string kind)
            {
                _previous = CurrentKind.Value;
                CurrentKind.Value = kind;
            }

            public void Dispose() => CurrentKind.Value = _previous;
        }

        private SmtpSettings GetSmtpSettings(SmtpProviderType provider = SmtpProviderType.Customer)
        {
            var configSection = provider == SmtpProviderType.Developer ? "Email:DeveloperSmtp" : "Email:CustomerSmtp";
            
            var settings = new SmtpSettings
            {
                Host = _configuration[$"{configSection}:Host"] ?? throw new InvalidOperationException($"SMTP Host not configured for {provider}"),
                Port = _configuration.GetValue<int>($"{configSection}:Port"),
                EnableSsl = _configuration.GetValue<bool>($"{configSection}:EnableSsl", true),
                Username = _configuration[$"{configSection}:Username"] ?? throw new InvalidOperationException($"SMTP Username not configured for {provider}"),
                Password = _configuration[$"{configSection}:Password"] ?? throw new InvalidOperationException($"SMTP Password not configured for {provider}"),
                FromEmail = _configuration[$"{configSection}:FromEmail"] ?? throw new InvalidOperationException($"From Email not configured for {provider}"),
                FromName = _configuration[$"{configSection}:FromName"] ?? "Kokomija",
                Timeout = _configuration.GetValue<int>("Email:Timeout", 30000)
            };

            return settings;
        }

        public async Task<string> LoadEmailTemplate(string templateName)
        {
            try
            {
                var templatePath = Path.Combine(_environment.ContentRootPath, "Views", "EmailTemplates", $"{templateName}.html");
                
                if (!File.Exists(templatePath))
                {
                    _logger.LogError("Email template not found: {TemplatePath}", templatePath);
                    throw new FileNotFoundException($"Email template not found: {templateName}");
                }

                var template = await File.ReadAllTextAsync(templatePath);
                _logger.LogInformation("Email template loaded successfully: {TemplateName}", templateName);
                
                return template;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading email template: {TemplateName}", templateName);
                throw;
            }
        }

        public async Task<bool> SendOrderConfirmationAsync(string to, OrderEmailData orderData)
        {
            using var mailKind = Kind(EmailKinds.OrderConfirmation);
            try
            {
                // Load the order confirmation template
                var template = await LoadEmailTemplate("OrderConfirmation");

                // Replace placeholders with actual data
                var emailBody = template
                    .Replace("{{ORDER_NUMBER}}", orderData.OrderNumber)
                    .Replace("{{ORDER_DATE}}", orderData.OrderDate)
                    .Replace("{{TOTAL_AMOUNT}}", orderData.TotalAmount.ToString("N2") + " PLN")
                    .Replace("{{SHIPPING_ADDRESS}}", orderData.ShippingAddress)
                    .Replace("{{ORDER_ITEMS}}", orderData.OrderItemsHtml)
                    .Replace("{{TRACK_ORDER_URL}}", orderData.TrackOrderUrl)
                    .Replace("{{WEBSITE_URL}}", orderData.WebsiteUrl)
                    .Replace("{{PRIVACY_URL}}", orderData.PrivacyUrl)
                    .Replace("{{CONTACT_URL}}", orderData.ContactUrl)
                    .Replace("{{CONTACT_EMAIL}}", System.Net.WebUtility.HtmlEncode(orderData.ContactEmail));

                // Send the email
                await SendEmailAsync(
                    to,
                    $"Potwierdzenie zamówienia #{orderData.OrderNumber} - Kokomija",
                    emailBody,
                    isHtml: true
                );

                _logger.LogInformation("Order confirmation email sent successfully to {Email} for order {OrderNumber}", 
                    to, orderData.OrderNumber);
                
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending order confirmation email to {Email} for order {OrderNumber}", 
                    to, orderData.OrderNumber);
                return false;
            }
        }

        public async Task<bool> SendOrderConfirmationAsync(string to, OrderEmailData orderData, string languageCode)
        {
            using var mailKind = Kind(EmailKinds.OrderConfirmation);
            try
            {
                var lang = languageCode.ToLower().Contains("pl") ? "PL" : "EN";
                var baseUrl = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com";
                
                // Load the localized order receipt template
                var template = await LoadEmailTemplate($"OrderReceipt_{lang}");

                // Build order items HTML
                var orderItemsHtml = orderData.OrderItemsHtml;

                // Get localized subject
                var subject = lang == "PL" 
                    ? $"Potwierdzenie zamówienia #{orderData.OrderNumber} - Kokomija"
                    : $"Order Confirmation #{orderData.OrderNumber} - Kokomija";

                // Replace placeholders with the order's real amounts (they used to be the total as the subtotal and 0.00
                // for delivery and VAT)
                var culture = orderData.MoneyCulture ?? System.Globalization.CultureInfo.GetCultureInfo(lang == "PL" ? "pl-PL" : "en-US");
                string Money(decimal value) => value.ToString("N2", culture) + " zł";
                var discountRow = orderData.DiscountAmount > 0
                    ? $"<tr><td style=\"padding: 12px 0; color: #64748b; font-size: 14px;\">{(lang == "PL" ? "Rabat" : "Discount")}:</td>"
                      + $"<td style=\"padding: 12px 0; color: #15803d; font-size: 14px; text-align: right;\">−{Money(orderData.DiscountAmount)}</td></tr>"
                    : "";
                var emailBody = template
                    .Replace("{{ORDER_NUMBER}}", System.Net.WebUtility.HtmlEncode(orderData.OrderNumber))
                    .Replace("{{ORDER_DATE}}", orderData.OrderDate)
                    .Replace("{{TOTAL_AMOUNT}}", Money(orderData.TotalAmount))
                    .Replace("{{SUBTOTAL}}", Money(orderData.Subtotal > 0 ? orderData.Subtotal : orderData.TotalAmount))
                    .Replace("{{SHIPPING_COST}}", Money(orderData.ShippingCost))
                    .Replace("{{TAX_AMOUNT}}", Money(orderData.TaxAmount))
                    .Replace("{{DISCOUNT_ROW}}", discountRow)
                    .Replace("{{SHIPPING_ADDRESS}}", orderData.ShippingAddress)
                    .Replace("{{ORDER_ITEMS}}", orderItemsHtml)
                    .Replace("{{TRACK_ORDER_URL}}", orderData.TrackOrderUrl)
                    .Replace("{{WEBSITE_URL}}", orderData.WebsiteUrl)
                    .Replace("{{PRIVACY_URL}}", orderData.PrivacyUrl)
                    .Replace("{{CONTACT_URL}}", orderData.ContactUrl)
                    .Replace("{{CONTACT_EMAIL}}", System.Net.WebUtility.HtmlEncode(orderData.ContactEmail))
                    .Replace("{{LOGO_URL}}", $"{baseUrl}/img/logo_black.png")
                    .Replace("{{YEAR}}", DateTime.Now.Year.ToString());

                // Send the email via customer SMTP
                await SendEmailAsync(to, subject, emailBody, SmtpProviderType.Customer, isHtml: true);

                _logger.LogInformation("Localized order confirmation ({Lang}) sent to {Email} for order {OrderNumber}", 
                    lang, to, orderData.OrderNumber);
                
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending localized order confirmation to {Email} for order {OrderNumber}", 
                    to, orderData.OrderNumber);
                return false;
            }
        }

        // The pieces of the return e-mails; everything the shopper or the staff typed is encoded
        private static string Encode(string? text) => System.Net.WebUtility.HtmlEncode(text ?? string.Empty);

        private static string Pln(decimal amount) => amount.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("pl-PL"));

        private static string ReturnFacts(Kokomija.Entity.ReturnRequest returnRequest, params (string Label, string Value)[] extra)
        {
            var rows = new List<(string Label, string Value)>
            {
                ("Numer zwrotu", $"{returnRequest.Id}"),
                ("Zamówienie", returnRequest.Order.OrderNumber),
                ("Produkt", returnRequest.OrderItem.ProductVariant.Product.Name)
            };
            rows.AddRange(extra);
            return "<div style='background-color: #F3F6F8; padding: 15px; border-radius: 10px; margin: 20px 0;'>"
                + string.Join("<br>", rows.Select(r => $"<strong>{Encode(r.Label)}:</strong> {Encode(r.Value)}"))
                + "</div>";
        }


        public async Task SendNewReturnRequestNotificationToAdminsAsync(int returnRequestId)
        {
            using var mailKind = Kind(EmailKinds.ReturnRequest);
            try
            {
                var returnRequest = await _unitOfWork.ReturnRequests.FirstOrDefaultAsync(rr => rr.Id == returnRequestId,
                    rr => rr.Order, rr => rr.OrderItem.ProductVariant.Product, rr => rr.User);

                if (returnRequest == null)
                {
                    _logger.LogWarning("Return request {ReturnRequestId} not found for admin notification", returnRequestId);
                    return;
                }

                // Everyone who runs the shop: Admin and Root, once each
                var admins = (await _users.GetUsersInRoleAsync("Admin"))
                    .Concat(await _users.GetUsersInRoleAsync("Root"))
                    .DistinctBy(u => u.Id)
                    .ToList();

                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
                var subject = $"Nowe zgłoszenie zwrotu nr {returnRequest.Id}";
                var body = $@"
                    <h2 style='color: #2C5F7E;'>Klient prosi o zwrot</h2>
                    <p>Nowe zgłoszenie czeka na Twoją decyzję:</p>
                    {ReturnFacts(returnRequest, ("Klient", $"{returnRequest.User.FirstName} {returnRequest.User.LastName} ({returnRequest.User.Email})"), ("Kwota", Pln(returnRequest.RequestedAmount)), ("Powód", ReturnReasons.Label(returnRequest.Reason, _localization)))}
                    <p><a href='{baseUrl}/AdminReturns/Details/{returnRequest.Id}' style='background-color: #2C5F7E; color: #ffffff; padding: 10px 20px; text-decoration: none; border-radius: 999px; display: inline-block;'>Sprawdź zwrot</a></p>";

                foreach (var admin in admins)
                {
                    await SendEmailAsync(admin.Email!, subject, body);
                }

                _logger.LogInformation("Return request notification sent to {AdminCount} admins for request {ReturnRequestId}", 
                    admins.Count, returnRequestId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending admin notification for return request {ReturnRequestId}", returnRequestId);
            }
        }

        public async Task SendNewsletterConfirmationAsync(string email, string confirmationUrl, string? language = null)
        {
            using var mailKind = Kind(EmailKinds.NewsletterConfirmation);
            try
            {
                var lang = NoticeMail.LanguageOf(language, System.Globalization.CultureInfo.CurrentUICulture.Name);
                string T(string key) => _localization.GetStringIn(key, NoticeMail.CultureOf(lang)) ?? key;
                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
                var mail = new NoticeMail
                {
                    Language = lang,
                    Title = T("Notice_ConfirmTitle"),
                    Intro = T("Notice_ConfirmIntro"),
                    ButtonText = T("Notice_ConfirmButton"),
                    ButtonUrl = confirmationUrl,
                    Reason = T("Notice_ConfirmReason")
                };
                var body = mail.Render(await LoadEmailTemplate(lang == "en" ? "Notice_EN" : "Notice_PL"), baseUrl);
                await SendEmailAsync(email, T("Notice_ConfirmSubject"), body, true);
                _logger.LogInformation("Newsletter confirmation email sent to {Email}", email);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending newsletter confirmation email to {Email}", email);
            }
        }

        public async Task SendNewsletterWelcomeAsync(string email, string unsubscribeToken, string? language = null)
        {
            using var mailKind = Kind(EmailKinds.NewsletterWelcome);
            try
            {
                var lang = NoticeMail.LanguageOf(language, System.Globalization.CultureInfo.CurrentUICulture.Name);
                string T(string key) => _localization.GetStringIn(key, NoticeMail.CultureOf(lang)) ?? key;
                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
                var choose = $"{baseUrl}/Newsletter/Unsubscribe?token={Uri.EscapeDataString(unsubscribeToken)}";
                var mail = new NoticeMail
                {
                    Language = lang,
                    Title = T("Notice_WelcomeTitle"),
                    Intro = T("Notice_WelcomeIntro"),
                    Items = new[]
                    {
                        new NoticeItem(T("Notice_WelcomeWhat"), null, new[] { T("Notice_TopicDiscounts"), T("Notice_TopicProducts"), T("Notice_TopicArticles") })
                    },
                    ButtonText = T("Notice_WelcomeButton"),
                    ButtonUrl = $"{baseUrl}{(lang == "en" ? "/en/products" : "/pl/produkty")}",
                    Reason = T("Notice_NewsletterReason"),
                    LeaveText = T("Notice_NewsletterLeave"),
                    LeaveUrl = choose
                };
                var body = mail.Render(await LoadEmailTemplate(lang == "en" ? "Notice_EN" : "Notice_PL"), baseUrl);
                await SendMarketingAsync(email, T("Notice_WelcomeSubject"), body, EmailKinds.NewsletterWelcome,
                    $"{baseUrl}/Newsletter/OneClick?token={Uri.EscapeDataString(unsubscribeToken)}");
                _logger.LogInformation("Newsletter welcome email sent to {Email}", email);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending newsletter welcome email to {Email}", email);
            }
        }

        /// <summary>The code never reaches a log. A failure goes to the caller, which tells the person signing in.</summary>
        public async Task SendStaffSignInCodeAsync(string email, string code, string languageCode)
        {
            using var mailKind = Kind(EmailKinds.StaffSignInCode);
            var lang = languageCode.ToLower().Contains("en") ? "EN" : "PL";
            var template = await LoadEmailTemplate($"StaffSignInCode_{lang}");
            var subject = lang == "PL" ? "Kod logowania - Kokomija" : "Sign-in code - Kokomija";
            await SendEmailAsync(email, subject, template.Replace("{{CODE}}", code), SmtpProviderType.Customer, isHtml: true);
        }

        public async Task SendPasswordResetAsync(string email, string resetUrl)
        {
            await SendPasswordResetAsync(email, resetUrl, "en");
        }

        public async Task SendPasswordResetAsync(string email, string resetUrl, string languageCode)
        {
            using var mailKind = Kind(EmailKinds.PasswordReset);
            try
            {
                var lang = languageCode.ToLower().Contains("pl") ? "PL" : "EN";
                var baseUrl = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com";
                
                var template = await LoadEmailTemplate($"PasswordReset_{lang}");
                
                var subject = lang == "PL" 
                    ? "Resetowanie hasła - Kokomija"
                    : "Reset your password - Kokomija";

                var emailBody = template
                    .Replace("{{RESET_URL}}", resetUrl)
                    .Replace("{{WEBSITE_URL}}", baseUrl)
                    .Replace("{{PRIVACY_URL}}", $"{baseUrl}/Privacy")
                    .Replace("{{LOGO_URL}}", $"{baseUrl}/img/logo_black.png")
                    .Replace("{{YEAR}}", DateTime.Now.Year.ToString());

                await SendEmailAsync(email, subject, emailBody, SmtpProviderType.Customer, isHtml: true);
                _logger.LogInformation("Password reset email ({Lang}) sent to {Email}", lang, email);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending password reset email to {Email}", email);
                throw;
            }
        }

        public async Task SendEmailVerificationAsync(string email, string verificationUrl, string languageCode)
        {
            using var mailKind = Kind(EmailKinds.EmailVerification);
            try
            {
                var lang = languageCode.ToLower().Contains("pl") ? "PL" : "EN";
                var baseUrl = _configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com";
                
                var template = await LoadEmailTemplate($"EmailVerification_{lang}");
                
                var subject = lang == "PL" 
                    ? "Potwierdź swój adres e-mail - Kokomija"
                    : "Verify your e-mail address - Kokomija";

                var emailBody = template
                    .Replace("{{VERIFICATION_URL}}", verificationUrl)
                    .Replace("{{WEBSITE_URL}}", baseUrl)
                    .Replace("{{PRIVACY_URL}}", $"{baseUrl}/Privacy")
                    .Replace("{{LOGO_URL}}", $"{baseUrl}/img/logo_black.png")
                    .Replace("{{YEAR}}", DateTime.Now.Year.ToString());

                await SendEmailAsync(email, subject, emailBody, SmtpProviderType.Customer, isHtml: true);
                _logger.LogInformation("Email verification ({Lang}) sent to {Email}", lang, email);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending email verification to {Email}", email);
                throw;
            }
        }

        // ---------- To the developer ----------

        /// <summary>The developer's address: Developer:Email, else RootUser:Email (the same account the developer pages open for).</summary>
        private string? DeveloperAddress()
        {
            var address = _configuration["Developer:Email"];
            return string.IsNullOrWhiteSpace(address) ? NullIfBlank(_configuration["RootUser:Email"]) : address.Trim();
        }

        private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        private string DeveloperText(string key) =>
            _localization.GetStringIn(key, System.Globalization.CultureInfo.GetCultureInfo("en-US")) ?? key;

        public async Task<bool> SendDeveloperNoticeAsync(string subject, NoticeMail mail)
        {
            using var mailKind = Kind(EmailKinds.Developer);
            var to = DeveloperAddress();
            if (to == null)
            {
                _logger.LogWarning("No developer address (Developer:Email): \"{Subject}\" not sent", subject);
                return false;
            }
            try
            {
                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
                var body = mail.Render(await LoadEmailTemplate("Notice_EN"), baseUrl);
                await SendEmailAsync(to, subject, body, SmtpProviderType.Developer, isHtml: true);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Developer e-mail \"{Subject}\" failed", subject);
                return false;
            }
        }

        public Task SendDeveloperAlertAsync(string subject, string message) =>
            SendDeveloperNoticeAsync(subject, new NoticeMail
            {
                Language = "en",
                Title = subject,
                Intro = string.Format(DeveloperText("DevMail_AlertIntro"), DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
                Items = [new NoticeItem(DeveloperText("DevMail_AlertWhat"), null,
                    message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))],
                Reason = DeveloperText("DevMail_Reason"),
            });

        public Task SendPayoutFailureNotificationAsync(string payoutId, string errorMessage) =>
            SendDeveloperNoticeAsync(string.Format(DeveloperText("DevMail_PayoutFailedSubject"), payoutId), new NoticeMail
            {
                Language = "en",
                Title = DeveloperText("DevMail_PayoutFailedTitle"),
                Intro = DeveloperText("DevMail_PayoutFailedIntro"),
                Items = [new NoticeItem(DeveloperText("DevMail_PayoutWhat"), null,
                [
                    string.Format(DeveloperText("DevMail_PayoutId"), payoutId),
                    string.Format(DeveloperText("DevMail_PayoutStripeSaid"), errorMessage),
                ])],
                ButtonText = DeveloperText("DevMail_EarningsButton"),
                ButtonUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/') + "/AdminDeveloper/Earnings",
                Reason = DeveloperText("DevMail_Reason"),
            });

        public Task SendPayoutSuccessNotificationAsync(string payoutId, decimal amount) =>
            SendDeveloperNoticeAsync(string.Format(DeveloperText("DevMail_PayoutPaidSubject"), EarningsReport.Money(amount)), new NoticeMail
            {
                Language = "en",
                Title = DeveloperText("DevMail_PayoutPaidTitle"),
                Intro = string.Format(DeveloperText("DevMail_PayoutPaidIntro"), EarningsReport.Money(amount)),
                Items = [new NoticeItem(DeveloperText("DevMail_PayoutWhat"), null, [string.Format(DeveloperText("DevMail_PayoutId"), payoutId)])],
                ButtonText = DeveloperText("DevMail_EarningsButton"),
                ButtonUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/') + "/AdminDeveloper/Earnings",
                Reason = DeveloperText("DevMail_Reason"),
            });

        private class SmtpSettings
        {
            public string Host { get; set; } = string.Empty;
            public int Port { get; set; }
            public bool EnableSsl { get; set; }
            public string Username { get; set; } = string.Empty;
            public string Password { get; set; } = string.Empty;
            public string FromEmail { get; set; } = string.Empty;
            public string FromName { get; set; } = string.Empty;
            public int Timeout { get; set; }
        }
    }
}
