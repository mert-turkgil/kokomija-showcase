using System.Net.Mail;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>The kinds of e-mail the log names, and which of them carry a sign-in.</summary>
    public static class EmailKinds
    {
        public const string OrderConfirmation = "OrderConfirmation";
        public const string OrderNotice = "OrderNotice";
        public const string ReturnRequest = "ReturnRequest";
        public const string PasswordReset = "PasswordReset";
        public const string EmailVerification = "EmailVerification";
        public const string StaffSignInCode = "StaffSignInCode";
        public const string NewsletterConfirmation = "NewsletterConfirmation";
        public const string NewsletterWelcome = "NewsletterWelcome";
        public const string Newsletter = "Newsletter";
        public const string WishlistAlert = "WishlistAlert";
        public const string Support = "Support";
        public const string ShopInquiry = "ShopInquiry";
        /// <summary>"Nowe zamówienie do spakowania", to the shop's own inbox.</summary>
        public const string ShopOrder = "ShopOrder";
        /// <summary>"Kończy się towar", to the shop's own inbox.</summary>
        public const string StockAlert = "StockAlert";
        public const string PaymentLink = "PaymentLink";
        public const string Developer = "Developer";
        public const string Test = "Test";

        /// <summary>
        /// A password link, a confirmation link, a sign-in code, a guest's link to their messages: whoever holds the
        /// message holds the access. Its copy is never stored, not even when it fails, so it can't be sent again from
        /// the log; the customer asks for a new one.
        /// </summary>
        public static bool IsSensitive(string? kind) =>
            kind is PasswordReset or EmailVerification or StaffSignInCode or Support;

        /// <summary>How long a failed message keeps its copy for sending again.</summary>
        public static readonly TimeSpan ResendWindow = TimeSpan.FromDays(7);

        /// <summary>How long the log keeps a row.</summary>
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(180);

        /// <summary>The mail server's own words, which tell a wrong password from a server that is down.</summary>
        public static string Describe(Exception error)
        {
            var parts = new List<string>();
            if (error is SmtpException smtp && smtp.StatusCode != SmtpStatusCode.GeneralFailure)
                parts.Add($"SMTP {(int)smtp.StatusCode}");
            for (var current = error; current != null; current = current.InnerException)
            {
                if (!string.IsNullOrWhiteSpace(current.Message) && !parts.Contains(current.Message.Trim()))
                    parts.Add(current.Message.Trim());
            }
            return StripeEventRules.Short(string.Join(" · ", parts), 1000);
        }
    }

    /// <summary>
    /// Writes the e-mail log (<see cref="EmailLog"/>). Each call uses its own database scope, so logging a mail never
    /// saves the caller's unfinished changes, and a failure to log never stops a mail: it is written to the app's log.
    /// </summary>
    public interface IEmailLogBook
    {
        /// <summary>A row for a message about to go out; its id, or null if the row couldn't be written.</summary>
        Task<int?> StartAsync(EmailLog entry);
        Task SentAsync(int? id);
        Task FailedAsync(int? id, string error, string body);

        /// <summary>A failed message that can still be sent again: not resent, its copy kept, within the week.</summary>
        Task<EmailLog?> ResendableAsync(int id);
        Task MarkResentAsync(int id);
    }

    public class EmailLogBook : IEmailLogBook
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<EmailLogBook> _logger;

        public EmailLogBook(IServiceScopeFactory scopes, ILogger<EmailLogBook> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        public async Task<int?> StartAsync(EmailLog entry)
        {
            try
            {
                entry.Recipient = Cut(entry.Recipient, 320);
                entry.Subject = Cut(entry.Subject, 300);
                entry.ReplyTo = entry.ReplyTo == null ? null : Cut(entry.ReplyTo, 320);
                entry.Sensitive = entry.Sensitive || EmailKinds.IsSensitive(entry.Kind);
                entry.Status = EmailLogStatus.Sending;
                entry.CreatedAt = DateTime.UtcNow;
                entry.Body = null;

                using var scope = _scopes.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await unitOfWork.Repository<EmailLog>().AddAsync(entry);
                await unitOfWork.SaveChangesAsync();
                return entry.Id;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not log an e-mail to {Recipient}", entry.Recipient);
                return null;
            }
        }

        public Task SentAsync(int? id) => UpdateAsync(id, row =>
        {
            row.Status = EmailLogStatus.Sent;
            row.SentAt = DateTime.UtcNow;
            row.Error = null;
            row.Body = null;
        });

        public Task FailedAsync(int? id, string error, string body) => UpdateAsync(id, row =>
        {
            row.Status = EmailLogStatus.Failed;
            row.Error = StripeEventRules.Short(error, 1000);
            row.Body = row.Sensitive ? null : body;
        });

        public async Task<EmailLog?> ResendableAsync(int id)
        {
            using var scope = _scopes.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var since = DateTime.UtcNow - EmailKinds.ResendWindow;
            return await unitOfWork.Repository<EmailLog>().FirstOrDefaultAsync(e =>
                e.Id == id && e.Status == EmailLogStatus.Failed && e.ResentAt == null && e.Body != null && !e.Sensitive && e.CreatedAt >= since);
        }

        public Task MarkResentAsync(int id) => UpdateAsync(id, row =>
        {
            row.ResentAt = DateTime.UtcNow;
            row.Body = null;
        });

        private async Task UpdateAsync(int? id, Action<EmailLog> change)
        {
            if (id is not int rowId)
                return;
            try
            {
                using var scope = _scopes.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var row = await unitOfWork.Repository<EmailLog>().FirstOrDefaultAsync(e => e.Id == rowId);
                if (row == null)
                    return;
                change(row);
                await unitOfWork.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not update e-mail log row {Id}", rowId);
            }
        }

        private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
    }
}
