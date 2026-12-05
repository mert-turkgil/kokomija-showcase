using System.Security.Cryptography;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace Kokomija.Services
{
    public static class SupportCategories
    {
        public const string Complaint = "complaint";

        /// <summary>Opened only by the public withdrawal form, so it isn't one of the choices in All.</summary>
        public const string Withdrawal = "withdrawal";

        /// <summary>Texts live in resx as Support_Category_{value}.</summary>
        public static readonly IReadOnlyList<string> All = new[] { "general", "order", "return", Complaint };

        /// <summary>By law a complaint (reklamacja) needs an answer within 14 days, or it counts as accepted.</summary>
        public const int ComplaintDays = 14;

        /// <summary>Days left to answer a complaint. Negative once the deadline has passed.</summary>
        public static int DaysLeft(DateTime createdAtUtc, DateTime utcNow) =>
            ComplaintDays - (int)Math.Floor((utcNow - createdAtUtc).TotalDays);
    }

    public record NewSupportTicket(string? UserId, string? GuestName, string? GuestEmail, string AuthorName, string Subject,
        string Category, int? OrderId, string Text);

    public interface ISupportService
    {
        /// <exception cref="InvalidDataException">A file isn't a picture. Nothing is saved.</exception>
        Task<SupportTicket> CreateAsync(NewSupportTicket ticket, IReadOnlyCollection<IFormFile>? photos = null);

        /// <exception cref="InvalidDataException">A file isn't a picture. Nothing is saved.</exception>
        Task AddMessageAsync(SupportTicket ticket, bool fromStaff, string authorName, string text, IReadOnlyCollection<IFormFile>? photos = null);

        Task SetClosedAsync(SupportTicket ticket, bool closed);

        /// <summary>The newest first, with attachments.</summary>
        Task<List<SupportMessage>> ThreadAsync(int ticketId);

        /// <summary>The file on disk, or null if it's gone. <paramref name="fileName"/> comes from the database.</summary>
        string? PhotoPath(string fileName);
    }

    public class SupportService : ISupportService
    {
        public const int MaxPhotos = 5;
        public const long MaxPhotoBytes = 10 * 1024 * 1024;
        public const int MaxTextLength = 4000;

        private const int MaxSide = 1600;
        private const int Quality = 82;

        private readonly IUnitOfWork _unitOfWork;
        private readonly string _folder;

        public SupportService(IUnitOfWork unitOfWork, IHostEnvironment environment)
        {
            _unitOfWork = unitOfWork;
            // Beside the site's files, not in wwwroot: a photo can hold a customer's address or a receipt
            _folder = Path.Combine(environment.ContentRootPath, "private", "support");
        }

        public async Task<SupportTicket> CreateAsync(NewSupportTicket input, IReadOnlyCollection<IFormFile>? photos = null)
        {
            var saved = await SavePhotosAsync(photos);

            var now = DateTime.UtcNow;
            var ticket = new SupportTicket
            {
                UserId = input.UserId,
                GuestName = input.GuestName,
                GuestEmail = input.GuestEmail,
                AccessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
                Subject = input.Subject,
                Category = SupportCategories.All.Contains(input.Category) || input.Category == SupportCategories.Withdrawal ? input.Category : SupportCategories.All[0],
                OrderId = input.OrderId,
                CreatedAt = now,
                LastMessageAt = now
            };
            ticket.Messages.Add(Message(input.AuthorName, false, input.Text, saved, now));

            await _unitOfWork.Repository<SupportTicket>().AddAsync(ticket);
            await _unitOfWork.SaveChangesAsync();
            return ticket;
        }

        public async Task AddMessageAsync(SupportTicket ticket, bool fromStaff, string authorName, string text, IReadOnlyCollection<IFormFile>? photos = null)
        {
            var saved = await SavePhotosAsync(photos);
            var now = DateTime.UtcNow;

            var message = Message(authorName, fromStaff, text, saved, now);
            message.TicketId = ticket.Id;
            await _unitOfWork.Repository<SupportMessage>().AddAsync(message);

            // A customer writing again reopens a closed ticket: whoever wrote last, the other side has the next move
            ticket.Status = fromStaff ? SupportStatus.WaitingForCustomer : SupportStatus.WaitingForShop;
            ticket.ClosedAt = null;
            ticket.LastMessageAt = now;
            await _unitOfWork.SaveChangesAsync();
        }

        public async Task SetClosedAsync(SupportTicket ticket, bool closed)
        {
            ticket.Status = closed ? SupportStatus.Closed : SupportStatus.WaitingForShop;
            ticket.ClosedAt = closed ? DateTime.UtcNow : null;
            await _unitOfWork.SaveChangesAsync();
        }

        public async Task<List<SupportMessage>> ThreadAsync(int ticketId) =>
            (await _unitOfWork.Repository<SupportMessage>().FindAsync(m => m.TicketId == ticketId, m => m.Attachments))
                .OrderBy(m => m.CreatedAt)
                .ToList();

        public string? PhotoPath(string fileName)
        {
            var path = Path.Combine(_folder, Path.GetFileName(fileName));
            return File.Exists(path) ? path : null;
        }

        private static SupportMessage Message(string author, bool fromStaff, string text, List<string> photos, DateTime now)
        {
            var message = new SupportMessage { AuthorName = author, IsFromStaff = fromStaff, Text = text, CreatedAt = now };
            foreach (var name in photos)
                message.Attachments.Add(new SupportAttachment { FileName = name });
            return message;
        }

        // Every photo is checked before the database is touched: one bad file saves nothing. What's kept is a new picture,
        // drawn from the pixels, so whatever else the upload carried is gone.
        private async Task<List<string>> SavePhotosAsync(IReadOnlyCollection<IFormFile>? photos)
        {
            var names = new List<string>();
            if (photos == null || photos.Count == 0) return names;
            if (photos.Count > MaxPhotos) throw new InvalidDataException("Too many photos.");

            Directory.CreateDirectory(_folder);
            try
            {
                foreach (var photo in photos)
                {
                    if (photo.Length > MaxPhotoBytes) throw new InvalidDataException("The photo is too large.");

                    var name = $"{Guid.NewGuid():N}.jpg";
                    names.Add(name);
                    await using var input = photo.OpenReadStream();
                    await Task.Run(() => ImageProcessing.ResizeToJpeg(input, Path.Combine(_folder, name), MaxSide, MaxSide, Quality, upscale: false));
                }
                return names;
            }
            catch
            {
                foreach (var name in names)
                {
                    var path = Path.Combine(_folder, name);
                    if (File.Exists(path)) File.Delete(path);
                }
                throw;
            }
        }
    }
}
