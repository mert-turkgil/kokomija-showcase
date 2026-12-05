using System.Globalization;

namespace Kokomija
{
    /// <summary>
    /// Numbers for machines, not people: JavaScript, &lt;input type="number"&gt; values and sort keys need "9.95",
    /// while the Polish culture prints "9,95" (a script syntax error, an empty number field, a wrong sort).
    /// In views: <c>@variant.Price.Inv()</c>.
    /// </summary>
    public static class InvariantNumbers
    {
        public static string Inv(this decimal value) => value.ToString(CultureInfo.InvariantCulture);
        public static string Inv(this decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        public static string Inv(this double value) => value.ToString(CultureInfo.InvariantCulture);
        public static string Inv(this float value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
