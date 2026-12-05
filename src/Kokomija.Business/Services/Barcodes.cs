using System.Globalization;
using System.Net;
using System.Text;

namespace Kokomija.Services
{
    /// <summary>
    /// Barcodes drawn as SVG on the server, so labels and packing lists print sharp at any size and need no outside service:
    /// EAN-13 for a product's GTIN (a 12-digit UPC-A is drawn as EAN-13 with a leading 0), Code 128 for SKUs and order
    /// numbers. The bars are worked out here and checked against an independent encoder and a scanner library.
    /// </summary>
    public static class Barcodes
    {
        private static readonly string[] LCodes = { "0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011" };
        private static readonly string[] GCodes = { "0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111" };
        private static readonly string[] RCodes = { "1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100" };
        private static readonly string[] Parity = { "LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL" };

        // Code 128 bar and space widths for values 0-106 (103-105 start A/B/C, 106 stop)
        private static readonly string[] Code128 =
        {
            "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
            "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
            "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
            "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
            "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
            "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
            "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
            "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
            "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
            "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
            "114131", "311141", "411131", "211412", "211214", "211232", "2331112"
        };

        /// <summary>The 13 digits to draw as EAN-13, or null when the code isn't one: GTIN-14 and EAN-8 need other symbols.</summary>
        public static string? Ean13Digits(string? gtin) => !Gtin.IsValid(gtin) ? null : gtin!.Length switch
        {
            13 => gtin,
            12 => "0" + gtin,
            _ => null
        };

        /// <summary>The 95 modules of an EAN-13 symbol, '1' a bar and '0' a space.</summary>
        public static string Ean13Modules(string digits)
        {
            if (digits.Length != 13 || !digits.All(char.IsAsciiDigit)) throw new ArgumentException("EAN-13 needs 13 digits.", nameof(digits));
            var parity = Parity[digits[0] - '0'];
            var bits = new StringBuilder("101");
            for (var i = 1; i <= 6; i++)
                bits.Append(parity[i - 1] == 'L' ? LCodes[digits[i] - '0'] : GCodes[digits[i] - '0']);
            bits.Append("01010");
            for (var i = 7; i <= 12; i++)
                bits.Append(RCodes[digits[i] - '0']);
            bits.Append("101");
            return bits.ToString();
        }

        /// <summary>Code 128 set B: letters, digits and punctuation, as on SKUs and order numbers.</summary>
        public static string Code128Modules(string text)
        {
            if (text.Length == 0 || text.Any(c => c < ' ' || c > '~')) throw new ArgumentException("Code 128 B takes printable ASCII only.", nameof(text));
            var values = new List<int> { 104 };
            values.AddRange(text.Select(c => c - ' '));
            var check = values[0];
            for (var i = 1; i < values.Count; i++) check += i * values[i];
            values.Add(check % 103);
            values.Add(106);

            var bits = new StringBuilder();
            foreach (var value in values)
            {
                var widths = Code128[value];
                for (var i = 0; i < widths.Length; i++)
                    bits.Append(i % 2 == 0 ? '1' : '0', widths[i] - '0');
            }
            return bits.ToString();
        }

        public static bool IsCode128Text(string? text) => !string.IsNullOrEmpty(text) && text.All(c => c >= ' ' && c <= '~');

        /// <summary>An EAN-13 symbol with its digits under it, in module units (95 wide plus the quiet zones).</summary>
        public static string Ean13Svg(string digits, string title)
        {
            var bits = Ean13Modules(digits);
            const int left = 11, right = 7, barHeight = 60, guardHeight = 66, textSize = 11;
            var width = left + bits.Length + right;
            var svg = Open(width, guardHeight + textSize, title);
            for (var start = 0; start < bits.Length;)
            {
                if (bits[start] == '0') { start++; continue; }
                var end = start;
                while (end < bits.Length && bits[end] == '1') end++;
                // The guards (start, middle, end) run down between the digit groups
                var guard = start < 3 || start >= 92 || (start >= 45 && start < 50);
                svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{left + start}\" y=\"0\" width=\"{end - start}\" height=\"{(guard ? guardHeight : barHeight)}\"/>");
                start = end;
            }
            var baseline = guardHeight + textSize - 1;
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{left - 2}\" y=\"{baseline}\" text-anchor=\"end\">{digits[0]}</text>");
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{left + 3 + 21}\" y=\"{baseline}\" text-anchor=\"middle\">{digits[1..7]}</text>");
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{left + 50 + 21}\" y=\"{baseline}\" text-anchor=\"middle\">{digits[7..]}</text>");
            return svg.Append("</svg>").ToString();
        }

        /// <summary>A Code 128 symbol, optionally with its text under it, in module units with 10-module quiet zones.</summary>
        public static string Code128Svg(string text, string title, bool withText = true)
        {
            var bits = Code128Modules(text);
            const int quiet = 10, barHeight = 50, textSize = 11;
            var width = quiet + bits.Length + quiet;
            var svg = Open(width, barHeight + (withText ? textSize + 2 : 0), title);
            for (var start = 0; start < bits.Length;)
            {
                if (bits[start] == '0') { start++; continue; }
                var end = start;
                while (end < bits.Length && bits[end] == '1') end++;
                svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{quiet + start}\" y=\"0\" width=\"{end - start}\" height=\"{barHeight}\"/>");
                start = end;
            }
            if (withText)
                svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{width / 2.0}\" y=\"{barHeight + textSize + 1}\" text-anchor=\"middle\">{WebUtility.HtmlEncode(text)}</text>");
            return svg.Append("</svg>").ToString();
        }

        private static StringBuilder Open(int width, int height, string title) => new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {width} {height}\" role=\"img\" aria-label=\"{WebUtility.HtmlEncode(title)}\" shape-rendering=\"crispEdges\" font-family=\"monospace\" font-size=\"11\" fill=\"#000\" preserveAspectRatio=\"xMidYMid meet\">")
            .Append(CultureInfo.InvariantCulture, $"<rect width=\"{width}\" height=\"{height}\" fill=\"#fff\"/>");
    }
}
