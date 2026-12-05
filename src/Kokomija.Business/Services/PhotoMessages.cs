namespace Kokomija.Services
{
    /// <summary>
    /// What staff read when a photo can't be used. An iPhone's HEIC photo gets its own answer, because the fix (send it as
    /// JPG) is something they can do, unlike a broken file.
    /// </summary>
    public static class PhotoMessages
    {
        public static bool IsHeic(string? fileName) =>
            fileName != null && (fileName.EndsWith(".heic", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".heif", StringComparison.OrdinalIgnoreCase));

        public static string Unreadable(ILocalizationService localizer, string? fileName) =>
            string.Format(localizer[IsHeic(fileName) ? "Draft_PhotoHeic" : "Draft_PhotoNotImage"], fileName ?? string.Empty);
    }
}
