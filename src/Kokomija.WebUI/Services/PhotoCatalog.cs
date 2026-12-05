using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Services
{
    /// <summary>One smaller copy of a photo: its width and its address.</summary>
    public sealed record PhotoSize(int Width, string Url);

    /// <summary>
    /// A photo on this site as pages use it: its address with a version (so the browser keeps it for a year), its size in
    /// pixels, and the WebP copies made so far (PhotoSizes). An outside photo (http…) has no size and no copies.
    /// </summary>
    public sealed record PhotoInfo(string Url, int Width, int Height, IReadOnlyList<PhotoSize> Sizes)
    {
        /// <summary>The copies as a srcset ("…w320.webp?v=… 320w, …"), or null while there are none.</summary>
        public string? SrcSet => Sizes.Count == 0
            ? null
            : string.Join(", ", Sizes.Select(s => $"{s.Url} {s.Width.ToString(CultureInfo.InvariantCulture)}w"));

        /// <summary>The smallest copy at least this wide (the largest when none is), or the photo itself without copies.</summary>
        public string Pick(int width) =>
            Sizes.FirstOrDefault(s => s.Width >= width)?.Url ?? Sizes.LastOrDefault()?.Url ?? Url;
    }

    public interface IPhotoCatalog
    {
        /// <summary>
        /// The photo at a stored address (/img/…, ~/img/…, img/…), or null when the file isn't there. Read from the disk once and
        /// then remembered; a photo whose copies are missing or older than it is queued for the worker.
        /// </summary>
        PhotoInfo? Find(string? url);

        /// <summary>The web path when the file exists, as <see cref="WebImages.Existing"/> answers, without a disk check per call.</summary>
        string? Existing(string? url);

        /// <summary>Forgets what is remembered of one photo (after its copies are made).</summary>
        void Forget(string webPath);

        /// <summary>Photos waiting for their copies (full paths), for PhotoSizesWorker.</summary>
        ChannelReader<string> Waiting { get; }

        /// <summary>The worker is done with a photo (made or failed): it is read again and may be queued again.</summary>
        void Done(string fullPath);
    }

    /// <summary>
    /// Remembers each photo for half an hour, so a page of 24 cards reads nothing from the disk; a photo still missing copies is
    /// read again after a minute. Only files under wwwroot/img are looked at, and only JPEG and PNG originals get copies.
    /// </summary>
    public sealed class PhotoCatalog : IPhotoCatalog
    {
        private static readonly TimeSpan Remember = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan RememberIncomplete = TimeSpan.FromMinutes(1);

        private readonly IMemoryCache _cache;
        private readonly ILogger<PhotoCatalog> _logger;
        private readonly string _webRoot;
        private readonly string _photoRoot;
        private readonly Channel<string> _waiting = Channel.CreateBounded<string>(
            new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
        private readonly ConcurrentDictionary<string, byte> _queued = new(StringComparer.OrdinalIgnoreCase);

        public PhotoCatalog(IWebHostEnvironment environment, IMemoryCache cache, ILogger<PhotoCatalog> logger)
        {
            _cache = cache;
            _logger = logger;
            _webRoot = Path.GetFullPath(environment.WebRootPath);
            _photoRoot = Path.Combine(_webRoot, "img") + Path.DirectorySeparatorChar;
        }

        public ChannelReader<string> Waiting => _waiting.Reader;

        public string? Existing(string? url)
        {
            if (Find(url) == null) return null;
            return url!.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : WebPath(url);
        }

        public PhotoInfo? Find(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return null;
            if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return new PhotoInfo(url, 0, 0, []);

            var webPath = WebPath(url);
            if (webPath == null)
                return null;

            return _cache.GetOrCreate("photo:" + webPath, entry =>
            {
                var (photo, complete) = Read(webPath);
                entry.AbsoluteExpirationRelativeToNow = complete ? Remember : RememberIncomplete;
                return photo;
            });
        }

        public void Forget(string webPath) => _cache.Remove("photo:" + webPath);

        // "~/img/a.jpg", "img/a.jpg?x" → "/img/a.jpg"; anything that would leave wwwroot → null
        private string? WebPath(string url)
        {
            var path = url.Split('?', '#')[0].Trim();
            var webPath = "/" + path.TrimStart('~', '/');
            var full = FullPath(webPath);
            return full.StartsWith(_webRoot, StringComparison.OrdinalIgnoreCase) ? webPath : null;
        }

        private string FullPath(string webPath) =>
            Path.GetFullPath(Path.Combine(_webRoot, webPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));

        private (PhotoInfo? Photo, bool Complete) Read(string webPath)
        {
            var full = FullPath(webPath);
            var file = new FileInfo(full);
            if (!file.Exists)
                return (null, false);

            var version = Version(file.LastWriteTimeUtc);
            var url = $"{webPath}?v={version}";
            if (!full.StartsWith(_photoRoot, StringComparison.OrdinalIgnoreCase) || !PhotoSizes.Wanted(full[_photoRoot.Length..]))
                return (new PhotoInfo(url, 0, 0, []), true);

            int width, height;
            try
            {
                (width, height) = ImageProcessing.GetSize(full);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _logger.LogWarning(ex, "Photo {Path} could not be read", webPath);
                return (new PhotoInfo(url, 0, 0, []), true);
            }

            // Copies older than the photo belong to a picture that was replaced under the same name: not offered
            var sizes = new List<PhotoSize>();
            var complete = true;
            foreach (var w in PhotoSizes.WidthsFor(width))
            {
                var size = new FileInfo(PhotoSizes.SizePath(full, w));
                if (size.Exists && size.LastWriteTimeUtc >= file.LastWriteTimeUtc)
                    sizes.Add(new PhotoSize(w, $"{PhotoSizes.SizePath(webPath, w)}?v={Version(size.LastWriteTimeUtc)}"));
                else
                    complete = false;
            }

            if (!complete && _queued.TryAdd(full, 0) && !_waiting.Writer.TryWrite(full))
                _queued.TryRemove(full, out _);
            return (new PhotoInfo(url, width, height, sizes), complete);
        }

        public void Done(string fullPath)
        {
            _queued.TryRemove(fullPath, out _);
            if (fullPath.StartsWith(_webRoot, StringComparison.OrdinalIgnoreCase))
                Forget("/" + Path.GetRelativePath(_webRoot, fullPath).Replace(Path.DirectorySeparatorChar, '/'));
        }

        private static string Version(DateTime written) =>
            (written.Ticks / TimeSpan.TicksPerSecond).ToString("x", CultureInfo.InvariantCulture);
    }
}
