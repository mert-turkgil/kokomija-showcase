using System.Text.RegularExpressions;

namespace Kokomija.Services
{
    /// <summary>
    /// The smaller copies of a photo that pages choose from (srcset): WebP, beside the original, named
    /// <c>{name}.w{width}.webp</c>, so <c>a1b2.jpg</c> has <c>a1b2.w640.webp</c>. A phone downloads the 640 copy of a product
    /// photo instead of the 1600 px JPEG. They are made once, in the background (PhotoSizesWorker), for every photo on the
    /// site, old or new, so no upload path has to remember them; the original stays for e-mail, Stripe and the zoom.
    /// </summary>
    public static partial class PhotoSizes
    {
        /// <summary>The widths made, as far as the original reaches; the original's own width is added below 1920.</summary>
        public static readonly IReadOnlyList<int> Widths = [320, 640, 960, 1280, 1600, 1920];

        public const int Largest = 1920;
        public const int Quality = 78;

        private static readonly string[] OriginalExtensions = [".jpg", ".jpeg", ".png"];

        [GeneratedRegex(@"^(?<stem>.+)\.w(?<width>\d{2,4})\.webp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex SizeName();

        // Uploads waiting to be saved (temp), unpublished products (drafts) and the logo get none
        private static readonly string[] SkippedFolders = ["temp", "drafts", "brand"];

        /// <summary>A JPEG or PNG: the kind of file sizes are made from (a size itself is WebP).</summary>
        public static bool IsOriginal(string path) =>
            OriginalExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether a file gets sizes, by its path inside wwwroot/img ("Products/12/a1b2.jpg"): an original in a photo folder,
        /// not one of the site's own pictures at the top of img/, and not in a temporary or skipped folder.
        /// </summary>
        public static bool Wanted(string pathInImg)
        {
            var parts = pathInImg.Split('/', '\\');
            return parts.Length > 1
                && IsOriginal(pathInImg)
                && !parts[..^1].Any(part => SkippedFolders.Contains(part, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>The widths an original of this width gets: never larger than itself, so nothing is blown up.</summary>
        public static IReadOnlyList<int> WidthsFor(int originalWidth)
        {
            if (originalWidth <= 0) return [];
            var widths = Widths.Where(w => w < originalWidth).ToList();
            if (originalWidth <= Largest) widths.Add(originalWidth);
            return widths;
        }

        /// <summary>The file of one size, beside the original: <c>/x/a1b2.jpg</c> → <c>/x/a1b2.w640.webp</c>. Works on disk paths and web paths.</summary>
        public static string SizePath(string originalPath, int width)
        {
            var extension = Path.GetExtension(originalPath);
            return originalPath[..^extension.Length] + $".w{width}.webp";
        }

        /// <summary>Reads a size's file name back: <c>a1b2.w640.webp</c> → (<c>a1b2</c>, 640).</summary>
        public static bool TryParse(string fileName, out string stem, out int width)
        {
            var match = SizeName().Match(fileName);
            stem = match.Success ? match.Groups["stem"].Value : string.Empty;
            width = match.Success ? int.Parse(match.Groups["width"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            return match.Success;
        }

        /// <summary>
        /// Whether a photo's sizes are all there and no older than the photo: a photo replaced under the same name gets new ones.
        /// </summary>
        public static bool Current(string originalPath, int originalWidth)
        {
            var original = File.GetLastWriteTimeUtc(originalPath);
            return WidthsFor(originalWidth).All(width =>
            {
                var size = new FileInfo(SizePath(originalPath, width));
                return size.Exists && size.LastWriteTimeUtc >= original;
            });
        }

        /// <summary>Makes every size of one photo (replacing older ones) and returns the widths written.</summary>
        public static IReadOnlyList<int> Make(string originalPath)
        {
            var (width, _) = ImageProcessing.GetSize(originalPath);
            var widths = WidthsFor(width);
            ImageProcessing.WriteWebpWidths(originalPath, widths.Select(w => (w, SizePath(originalPath, w))), Quality);
            return widths;
        }

        /// <summary>
        /// Sizes in a folder whose photo is gone (deleted or replaced under another name), so they don't pile up. A size counts as
        /// its photo's while any original with its name remains.
        /// </summary>
        public static IEnumerable<string> Orphans(string folder)
        {
            if (!Directory.Exists(folder)) yield break;
            foreach (var file in Directory.EnumerateFiles(folder, "*.webp"))
            {
                if (!TryParse(Path.GetFileName(file), out var stem, out _)) continue;
                var hasOriginal = OriginalExtensions.Any(extension => File.Exists(Path.Combine(folder, stem + extension)));
                if (!hasOriginal) yield return file;
            }
        }
    }
}
