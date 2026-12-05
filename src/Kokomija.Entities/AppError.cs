using System.ComponentModel.DataAnnotations;

namespace Kokomija.Entity
{
    /// <summary>
    /// One kind of error the site logged (ErrorLogWriter): the same message from the same place counts up on one row instead of
    /// filling a file nobody reads. Root reads them under Dla dewelopera → Błędy strony; a new one, or one that keeps coming, is
    /// e-mailed to the developer.
    /// </summary>
    public class AppError
    {
        [Key]
        public int Id { get; set; }

        /// <summary>SHA-256 of where it came from and its message with the numbers taken out (ErrorLogRules.Fingerprint).</summary>
        [Required]
        [MaxLength(64)]
        public string Fingerprint { get; set; } = string.Empty;

        [MaxLength(20)]
        public string Level { get; set; } = "Error";

        /// <summary>The logger's category: the class that logged it.</summary>
        [MaxLength(256)]
        public string Category { get; set; } = string.Empty;

        [MaxLength(2000)]
        public string Message { get; set; } = string.Empty;

        [MaxLength(256)]
        public string? ExceptionType { get; set; }

        /// <summary>The last occurrence's exception, with its stack.</summary>
        [MaxLength(8000)]
        public string? Detail { get; set; }

        /// <summary>The last occurrence's address, when it came from a request.</summary>
        [MaxLength(512)]
        public string? Path { get; set; }

        public int Count { get; set; }
        public DateTime FirstSeen { get; set; } = DateTime.UtcNow;
        public DateTime LastSeen { get; set; } = DateTime.UtcNow;

        /// <summary>When the developer was last e-mailed about it.</summary>
        public DateTime? AlertedAt { get; set; }

        /// <summary>Marked solved by the developer; it opens again if it comes back.</summary>
        public DateTime? ResolvedAt { get; set; }
    }
}
