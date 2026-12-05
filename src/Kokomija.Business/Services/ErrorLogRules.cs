using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kokomija.Services
{
    /// <summary>
    /// The rules of the site's own error log (AppError): which errors are the same one, when the developer is e-mailed, and how long a
    /// row is kept.
    /// </summary>
    public static partial class ErrorLogRules
    {
        /// <summary>A row not seen for this long goes (LastSeen).</summary>
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(90);

        /// <summary>The counts at which an error that keeps coming is e-mailed again.</summary>
        public static readonly IReadOnlyList<int> Thresholds = new[] { 10, 100, 1000, 10000 };

        /// <summary>At most one e-mail per error in this time.</summary>
        public static readonly TimeSpan Quiet = TimeSpan.FromHours(6);

        [GeneratedRegex(@"\d+")]
        private static partial Regex Digits();

        [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
        private static partial Regex Guids();

        /// <summary>
        /// The same error is the same class, the same exception type and the same message once ids, numbers and guids are taken out
        /// ("Order 12 failed" and "Order 13 failed" are one row). A message template, when the logger gave one, is used as it is.
        /// </summary>
        public static string Fingerprint(string category, string? template, string message, string? exceptionType)
        {
            var text = template ?? Digits().Replace(Guids().Replace(message, "{guid}"), "#");
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{category}\n{exceptionType}\n{text}"));
            return Convert.ToHexString(bytes);
        }

        /// <summary>A new error is e-mailed; one that keeps coming, when its count passes a threshold, at most once in six hours.</summary>
        public static bool ShouldAlert(int countBefore, int countAfter, DateTime? alertedAt, DateTime now)
        {
            if (countBefore == 0) return true;
            if (alertedAt is DateTime last && now - last < Quiet) return false;
            return Thresholds.Any(t => countBefore < t && countAfter >= t);
        }
    }
}
