namespace Kokomija.Entity
{
    /// <summary>
    /// Every e-mail the shop tried to send: to whom, what about, when, and whether the mail server took it. It answers
    /// "did the customer get the e-mail?" without a database client: a Failed row carries the server's own words, a
    /// Sent row means the server accepted it (the rest is the customer's inbox and spam folder).
    /// The message itself is not kept once it is sent. A failed one keeps its copy for a week, so staff can send it
    /// again; mail that carries a sign-in or password link never keeps it (<see cref="Sensitive"/>).
    /// </summary>
    public class EmailLog
    {
        public int Id { get; set; }

        /// <summary>What the e-mail is (OrderConfirmation, PasswordReset…), when the sender says; null for the rest.</summary>
        public string? Kind { get; set; }

        public string Recipient { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public string? ReplyTo { get; set; }

        /// <summary>Sent through the developer's mail server (system reports, commission) rather than the shop's.</summary>
        public bool Developer { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SentAt { get; set; }
        public EmailLogStatus Status { get; set; } = EmailLogStatus.Sending;

        /// <summary>What the mail server said when it refused.</summary>
        public string? Error { get; set; }

        /// <summary>True for a message carrying a link or code that signs someone in: its copy is never stored.</summary>
        public bool Sensitive { get; set; }

        /// <summary>The message's copy, kept only on a failed row until it is sent again or a week passes.</summary>
        public string? Body { get; set; }
        public bool IsHtml { get; set; } = true;

        /// <summary>When staff sent this failed message again. The new try is its own row; this one stays as the record.</summary>
        public DateTime? ResentAt { get; set; }
    }

    public enum EmailLogStatus
    {
        /// <summary>Handed to the mail server; no answer yet (or the app stopped while waiting).</summary>
        Sending,
        Sent,
        Failed
    }
}
