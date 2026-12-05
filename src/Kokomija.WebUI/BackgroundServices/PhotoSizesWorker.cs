using System.Collections.Concurrent;
using Kokomija.Services;

namespace Kokomija.BackgroundServices
{
    /// <summary>What the photo worker has done since the site started, for the developer's page.</summary>
    public sealed class PhotoSizesProgress
    {
        private int _photos, _checked, _made, _failed, _removed;

        public int Photos => _photos;
        public int Checked => _checked;
        public int Made => _made;
        public int Failed => _failed;
        public int Removed => _removed;
        public DateTime? WalkStartedUtc { get; private set; }
        public DateTime? WalkEndedUtc { get; private set; }
        public bool Walking => WalkStartedUtc != null && WalkEndedUtc == null;

        internal void StartWalk(int photos)
        {
            Interlocked.Exchange(ref _photos, photos);
            Interlocked.Exchange(ref _checked, 0);
            WalkStartedUtc = DateTime.UtcNow;
            WalkEndedUtc = null;
        }

        internal void Checked1() => Interlocked.Increment(ref _checked);
        internal void Made1() => Interlocked.Increment(ref _made);
        internal void Failed1() => Interlocked.Increment(ref _failed);
        internal void Removed1() => Interlocked.Increment(ref _removed);
        internal void EndWalk() => WalkEndedUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Makes the WebP sizes of the photos under wwwroot/img (PhotoSizes). Photos a page has just shown come first (PhotoCatalog
    /// queues them), so a new product's photos have their sizes within seconds of being seen. Once a day it walks every photo
    /// folder: old photos get their sizes, and sizes whose photo is gone are removed. One photo at a time, with a pause after each,
    /// so the shared server stays free for shoppers.
    /// </summary>
    public sealed class PhotoSizesWorker : BackgroundService
    {
        private static readonly TimeSpan FirstWalk = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan WalkEvery = TimeSpan.FromHours(24);
        private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

        private readonly IPhotoCatalog _catalog;
        private readonly PhotoSizesProgress _progress;
        private readonly ILogger<PhotoSizesWorker> _logger;
        private readonly string _photoRoot;

        // A photo that can't be read is tried again only once it changes
        private readonly ConcurrentDictionary<string, DateTime> _failed = new(StringComparer.OrdinalIgnoreCase);

        public PhotoSizesWorker(IPhotoCatalog catalog, PhotoSizesProgress progress, IWebHostEnvironment environment,
            ILogger<PhotoSizesWorker> logger)
        {
            _catalog = catalog;
            _progress = progress;
            _logger = logger;
            _photoRoot = Path.Combine(environment.WebRootPath, "img");
        }

        protected override async Task ExecuteAsync(CancellationToken stop)
        {
            var nextWalk = DateTime.UtcNow + FirstWalk;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await MakeWaitingAsync(stop);

                    if (DateTime.UtcNow >= nextWalk)
                    {
                        await WalkAsync(stop);
                        nextWalk = DateTime.UtcNow + WalkEvery;
                        continue;
                    }

                    // Asleep until a page queues a photo or the walk is due
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    wait.CancelAfter(nextWalk - DateTime.UtcNow);
                    try
                    {
                        await _catalog.Waiting.WaitToReadAsync(wait.Token);
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                    {
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
        }

        private async Task MakeWaitingAsync(CancellationToken stop)
        {
            while (_catalog.Waiting.TryRead(out var path))
            {
                try
                {
                    if (await MakeAsync(path, stop))
                        await Task.Delay(Pause, stop);
                }
                finally
                {
                    _catalog.Done(path);   // read again, and free to be queued again
                }
            }
        }

        private async Task WalkAsync(CancellationToken stop)
        {
            if (!Directory.Exists(_photoRoot)) return;

            List<string> photos;
            try
            {
                photos = Directory.EnumerateFiles(_photoRoot, "*.*", SearchOption.AllDirectories)
                    .Where(file => PhotoSizes.Wanted(Path.GetRelativePath(_photoRoot, file)))
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "The photo folders could not be listed");
                return;
            }

            _progress.StartWalk(photos.Count);
            var made = 0;
            foreach (var photo in photos)
            {
                await MakeWaitingAsync(stop);   // what pages are showing goes first
                if (await MakeAsync(photo, stop))
                {
                    made++;
                    _catalog.Done(photo);
                    await Task.Delay(Pause, stop);
                }
                _progress.Checked1();
            }

            var removed = RemoveOrphans();
            _progress.EndWalk();
            if (made > 0 || removed > 0)
                _logger.LogInformation("Photo sizes: {Made} of {Photos} photos made, {Removed} sizes of deleted photos removed", made, photos.Count, removed);
        }

        // Sizes are written largest first, so a current smallest one means the whole set is there
        private static bool Done(string photo)
        {
            try
            {
                var written = File.GetLastWriteTimeUtc(photo);
                var smallest = new FileInfo(PhotoSizes.SizePath(photo, PhotoSizes.Widths[0]));
                if (smallest.Exists && smallest.LastWriteTimeUtc >= written)
                    return true;
                var (width, _) = ImageProcessing.GetSize(photo);
                return PhotoSizes.Current(photo, width);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return false;   // MakeAsync tries, and records the failure
            }
        }

        // True when it made the sizes or tried and failed; false when there was nothing to do
        private async Task<bool> MakeAsync(string photo, CancellationToken stop)
        {
            try
            {
                if (!File.Exists(photo)) return false;
                var written = File.GetLastWriteTimeUtc(photo);
                if (_failed.TryGetValue(photo, out var failedAt) && failedAt == written) return false;
                if (Done(photo)) return false;

                await Task.Run(() => PhotoSizes.Make(photo), stop);
                _failed.TryRemove(photo, out _);
                _progress.Made1();
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A damaged or unsupported file: pages keep showing the original
                _failed[photo] = File.Exists(photo) ? File.GetLastWriteTimeUtc(photo) : DateTime.MinValue;
                _progress.Failed1();
                _logger.LogWarning(ex, "Sizes of photo {Photo} could not be made", Path.GetRelativePath(_photoRoot, photo));
                return true;
            }
        }

        private int RemoveOrphans()
        {
            var removed = 0;
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(_photoRoot, "*", SearchOption.AllDirectories).Prepend(_photoRoot))
                {
                    foreach (var orphan in PhotoSizes.Orphans(folder).ToList())
                    {
                        try
                        {
                            File.Delete(orphan);
                            removed++;
                            _progress.Removed1();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            _logger.LogDebug(ex, "Size {File} could not be removed", orphan);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "The photo folders could not be listed for old sizes");
            }
            return removed;
        }
    }
}
