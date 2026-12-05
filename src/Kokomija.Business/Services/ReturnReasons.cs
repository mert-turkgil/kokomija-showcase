namespace Kokomija.Services
{
    /// <summary>
    /// The reasons a shopper can give for a return: the value stored on the request and its resx key, so the form
    /// and the admin show the same words in the reader's language.
    /// </summary>
    public static class ReturnReasons
    {
        /// <summary>Stored when the shopper gives no reason: they don't have to.</summary>
        public const string NotGiven = "Not given";

        public static readonly (string Value, string Key)[] All =
        {
            ("Defective or damaged item", "Return_Reason_Defective"),
            ("Wrong item received", "Return_Reason_Wrong"),
            ("Item doesn't match description", "Return_Reason_NotAsDescribed"),
            ("Wrong size ordered", "Return_Reason_Size"),
            ("No longer needed", "Return_Reason_NotNeeded"),
            ("Quality not as expected", "Return_Reason_Quality"),
            ("Other", "Return_Reason_Other"),
        };

        /// <summary>The reason in the reader's language; an older free-text reason stays as it was stored.</summary>
        public static string Label(string? reason, ILocalizationService localizer)
        {
            if (reason == NotGiven) return localizer["Return_Reason_None"];
            var key = All.FirstOrDefault(r => r.Value == reason).Key;
            return key != null ? localizer[key] : reason ?? string.Empty;
        }
    }
}
