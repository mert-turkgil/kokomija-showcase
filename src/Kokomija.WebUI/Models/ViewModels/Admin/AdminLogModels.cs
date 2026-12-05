using Kokomija.Entity;

namespace Kokomija.Models.ViewModels.Admin
{
    /// <summary>Wysłane e-maile (AdminEmailLogController).</summary>
    public class AdminEmailLogViewModel
    {
        public string Tab { get; set; } = "all";
        public int All { get; set; }
        /// <summary>Refused and not sent again, of any age.</summary>
        public int Failed { get; set; }
        /// <summary>Of those, the ones that can still be sent again (this week, copy kept, no sign-in link).</summary>
        public int Resendable { get; set; }
        public IReadOnlyList<AdminEmailLogRow> Rows { get; set; } = Array.Empty<AdminEmailLogRow>();
        public int Page { get; set; } = 1;
        public int Pages { get; set; } = 1;
        /// <summary>"Mail goes out through host:port from address", or null when no server is set.</summary>
        public string? Server { get; set; }
        /// <summary>The signed-in staff member's address, offered for the test message.</summary>
        public string? Me { get; set; }
    }

    public record AdminEmailLogRow(int Id, DateTime CreatedAt, string Recipient, string Subject, string? Kind, EmailLogStatus Status,
        string? Error, DateTime? ResentAt, bool Developer, bool CanResend, bool Sensitive);

    /// <summary>Zdarzenia Stripe (AdminStripeEventsController, the developer only): the newest 30, the rest in Stripe.</summary>
    public class AdminStripeEventsViewModel
    {
        public string Tab { get; set; } = "all";
        public int All { get; set; }
        public int Failed { get; set; }
        public int Ignored { get; set; }
        public IReadOnlyList<AdminStripeEventRow> Rows { get; set; } = Array.Empty<AdminStripeEventRow>();
        /// <summary>Stripe's own list of events, for everything older or not shown here.</summary>
        public string StripeEventsUrl => $"https://dashboard.stripe.com/{(LiveKeys ? "" : "test/")}events";
        /// <summary>The site runs on live keys (the Dashboard links then go to live data).</summary>
        public bool LiveKeys { get; set; }
    }

    public record AdminStripeEventRow(string EventId, string Type, string? ObjectId, bool LiveMode, DateTime ReceivedAt, DateTime? ProcessedAt,
        StripeEventStatus Status, int Attempts, string? LastError, bool CanRerun);
}
