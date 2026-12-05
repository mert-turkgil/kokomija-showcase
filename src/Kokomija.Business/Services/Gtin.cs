namespace Kokomija.Services
{
    /// <summary>
    /// The barcodes on retail goods (EAN-8, UPC-A, EAN-13, GTIN-14): digits only, and the last one is a check digit worked out
    /// from the rest, so most typing slips are caught. Real codes come from GS1; the shop never invents one.
    /// </summary>
    public static class Gtin
    {
        public static bool IsValid(string? code) =>
            code is { Length: 8 or 12 or 13 or 14 } && code.All(char.IsAsciiDigit) && CheckDigit(code[..^1]) == code[^1] - '0';

        /// <summary>The digit that should follow <paramref name="body"/>: weights 3 and 1 from the right, up to the next ten.</summary>
        public static int CheckDigit(string body)
        {
            var sum = 0;
            for (var i = 0; i < body.Length; i++)
            {
                var digit = body[body.Length - 1 - i] - '0';
                sum += i % 2 == 0 ? digit * 3 : digit;
            }
            return (10 - sum % 10) % 10;
        }

        /// <summary>A pasted or scanned code as staff type it: spaces and dashes go, nothing else is changed.</summary>
        public static string? Clean(string? code)
        {
            var cleaned = new string((code ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
            return cleaned.Length == 0 ? null : cleaned;
        }
    }
}
