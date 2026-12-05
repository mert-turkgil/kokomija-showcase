namespace Kokomija.Entity
{
    /// <summary>
    /// One row per webhook event Stripe delivered, keyed on Stripe's own event id (evt_…). It is the gate (the row is
    /// written before anything runs, so a second delivery of the same event can't run it again) and the record that
    /// answers "did Stripe tell us, and what did we do with it". The event's content is not kept: it carries the
    /// buyer's details, and Stripe keeps it for 30 days by its id, which is how a failed one is run again.
    /// </summary>
    public class StripeEvent
    {
        /// <summary>Stripe's event id; the primary key.</summary>
        public string EventId { get; set; } = string.Empty;

        /// <summary>Stripe's event type, e.g. "checkout.session.completed".</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>The id of what the event is about (a Checkout Session, a charge, a coupon), to find it in Stripe.</summary>
        public string? ObjectId { get; set; }

        public bool LiveMode { get; set; }

        public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastAttemptAt { get; set; }
        public DateTime? ProcessedAt { get; set; }

        public StripeEventStatus Status { get; set; } = StripeEventStatus.Received;

        /// <summary>How many times it was run: Stripe's own retries and runs started by Root included.</summary>
        public int Attempts { get; set; }

        /// <summary>Why the last run failed; cleared when a run succeeds.</summary>
        public string? LastError { get; set; }

        /// <summary>SHA-256 of the delivered body, so two deliveries can be compared without keeping the content.</summary>
        public string PayloadHash { get; set; } = string.Empty;
    }

    public enum StripeEventStatus
    {
        /// <summary>Written; it is running now, or a run was cut short (see LastAttemptAt).</summary>
        Received,
        /// <summary>It ran to the end.</summary>
        Processed,
        /// <summary>It stopped with an error; Stripe was told to try again.</summary>
        Failed,
        /// <summary>Checked and recorded, but the shop does nothing with this kind of event.</summary>
        Ignored
    }
}
