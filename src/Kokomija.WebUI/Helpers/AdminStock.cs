using System.Globalization;
using Kokomija.Services;

namespace Kokomija
{
    /// <summary>
    /// How much is in stock, in the unit staff count: a pack product's stock is packs ("2 498 paczek"), a single's is pieces.
    /// Calling both "sztuk" made a 10-pack's 2 498 look like 2 498 pieces.
    /// </summary>
    public static class AdminStock
    {
        public static string Label(ILocalizationService localizer, int count, int packSize, string language)
        {
            var number = count.ToString("N0", CultureInfo.GetCultureInfo("pl-PL"));
            var key = packSize > 1 ? "AdminStock_Packs" : "AdminHome_Pieces";
            return string.Format(localizer[Plurals.Key(key, count, language)], number);
        }
    }
}
