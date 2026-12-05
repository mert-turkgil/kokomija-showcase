using System.Text.RegularExpressions;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>
    /// How long a return's photos stay. They're the shop's evidence if a buyer disputes a refund or a refusal, so they
    /// outlast the return by the two years a buyer can claim; a return the buyer called off proves nothing.
    /// </summary>
    public static class ReturnPhotoRules
    {
        public const int KeptMonths = 24;
        public const int CalledOffDays = 30;

        public static bool Expired(ReturnRequest request, DateTime utcNow) => request.Status switch
        {
            ReturnRequestStatus.Cancelled => request.RequestedAt.AddDays(CalledOffDays) < utcNow,
            ReturnRequestStatus.Completed or ReturnRequestStatus.Rejected => (request.ReviewedAt ?? request.RequestedAt).AddMonths(KeptMonths) < utcNow,
            _ => false
        };
    }

    public interface IReturnPhotos
    {
        /// <summary>Redraws the file as a JPEG beside the site; the name to store, or null when it isn't a readable image.</summary>
        Task<string?> SaveAsync(IFormFile photo);

        /// <summary>Where a stored photo is on disk, or null when it's gone. Only an authorised action may serve it.</summary>
        string? PathOf(string stored);

        /// <summary>Moves photos out of the old public folder and rewrites what pointed at them. Safe to run again.</summary>
        Task<int> MoveOldPhotosAsync();

        /// <summary>Deletes photos past their time, and files no return points at.</summary>
        Task<int> SweepAsync(DateTime? utcNow = null);
    }

    /// <summary>A return's photos live in private/returns, outside wwwroot, so a link alone never shows a customer's parcel.</summary>
    public class ReturnPhotos : IReturnPhotos
    {
        private const string OldPrefix = "/img/ReturnRequests/";
        private const int MaxSide = 1600;

        private static readonly Regex InlinePhoto = new(@"<p><a href=""/img/ReturnRequests/[^""]+""[^>]*><img[^>]*></a></p>|<img[^>]*src=""/img/ReturnRequests/[^""]+""[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PhotoUrl = new(@"src=""/img/ReturnRequests/([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<ReturnPhotos> _logger;
        private readonly string _folder;
        private readonly string _oldFolder;

        public ReturnPhotos(IUnitOfWork unitOfWork, IHostEnvironment environment, ILogger<ReturnPhotos> logger)
        {
            _unitOfWork = unitOfWork;
            _logger = logger;
            _folder = Path.Combine(environment.ContentRootPath, "private", "returns");
            _oldFolder = Path.Combine(environment.ContentRootPath, "wwwroot", "img", "ReturnRequests");
        }

        public async Task<string?> SaveAsync(IFormFile photo)
        {
            Directory.CreateDirectory(_folder);
            var name = $"ret_{Guid.NewGuid():N}.jpg";
            var path = Path.Combine(_folder, name);
            try
            {
                await using var input = new MemoryStream();
                await photo.CopyToAsync(input);
                input.Position = 0;
                await Task.Run(() => ImageProcessing.ResizeToJpeg(input, path, MaxSide, MaxSide, 82, upscale: false));
                return name;
            }
            catch (Exception ex)
            {
                _logger.LogInformation(ex, "Return photo {FileName} is not a readable image", photo.FileName);
                if (File.Exists(path)) File.Delete(path);
                return null;
            }
        }

        public string? PathOf(string stored)
        {
            var name = Path.GetFileName(stored);
            if (string.IsNullOrEmpty(name)) return null;

            // A photo waiting for the first move is still in the old folder
            foreach (var folder in new[] { _folder, _oldFolder })
            {
                var path = Path.Combine(folder, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        public async Task<int> MoveOldPhotosAsync()
        {
            var images = _unitOfWork.Repository<ReturnRequestImage>();

            foreach (var row in await images.FindAsync(i => i.ImageUrl.StartsWith(OldPrefix)))
            {
                row.ImageUrl = Path.GetFileName(row.ImageUrl);
                images.Update(row);
            }

            // The description used to carry the photos as HTML: each becomes a row, and the HTML goes
            foreach (var request in await _unitOfWork.ReturnRequests.FindAsync(r => r.Description.Contains(OldPrefix), r => r.Images))
            {
                foreach (Match match in PhotoUrl.Matches(request.Description))
                {
                    var name = Path.GetFileName(match.Groups[1].Value);
                    if (request.Images.All(i => Path.GetFileName(i.ImageUrl) != name))
                        await images.AddAsync(new ReturnRequestImage { ReturnRequestId = request.Id, ImageUrl = name, UploadedAt = request.RequestedAt });
                }
                request.Description = InlinePhoto.Replace(request.Description, string.Empty);
                _unitOfWork.ReturnRequests.Update(request);
            }
            await _unitOfWork.SaveChangesAsync();

            // The rows come first: PathOf finds a photo in either folder, so stopping here loses nothing
            if (!Directory.Exists(_oldFolder)) return 0;
            Directory.CreateDirectory(_folder);
            var moved = 0;
            foreach (var file in Directory.GetFiles(_oldFolder))
            {
                File.Move(file, Path.Combine(_folder, Path.GetFileName(file)), overwrite: true);
                moved++;
            }
            return moved;
        }

        public async Task<int> SweepAsync(DateTime? utcNow = null)
        {
            var now = utcNow ?? DateTime.UtcNow;
            var images = _unitOfWork.Repository<ReturnRequestImage>();

            var all = (await images.FindAsync(i => true, i => i.ReturnRequest)).ToList();
            var expired = all.Where(i => ReturnPhotoRules.Expired(i.ReturnRequest, now)).ToList();
            if (expired.Count > 0)
            {
                images.RemoveRange(expired);
                await _unitOfWork.SaveChangesAsync();
            }

            if (!Directory.Exists(_folder)) return 0;

            // One form's photos are shared by each item on it: a file goes only when no row points at it
            var kept = all.Except(expired).Select(i => Path.GetFileName(i.ImageUrl)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var deleted = 0;
            foreach (var file in Directory.GetFiles(_folder))
            {
                // Young files may belong to a form still being saved
                if (kept.Contains(Path.GetFileName(file)) || File.GetCreationTimeUtc(file) > now.AddHours(-24)) continue;
                File.Delete(file);
                deleted++;
            }
            return deleted;
        }
    }
}
