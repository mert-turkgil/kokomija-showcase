using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>
    /// Requests from the shop's staff to the developer: today a new 3D object for the home page wardrobes. A request is saved
    /// first and then e-mailed to the developer (Developer:Email, else RootUser:Email, in English); a failed e-mail never loses
    /// it, because the developer page lists every request. Staff see on their panel whether theirs is still waiting.
    /// </summary>
    public interface IDeveloperRequestService
    {
        public const int MaxLength = 1000;

        /// <returns>null when the words are empty or too long (nothing is saved).</returns>
        Task<DeveloperRequest?> CreateAsync(string topic, string? details, string? requestedById, string requestedBy);

        /// <summary>The newest first, the waiting ones before the done ones.</summary>
        Task<IReadOnlyList<DeveloperRequest>> ListAsync(string? topic = null, int take = 100);

        Task<int> WaitingCountAsync();

        /// <returns>false when there is no such request or it was already done.</returns>
        Task<bool> MarkDoneAsync(int id);
    }

    public class DeveloperRequestService : IDeveloperRequestService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEmailService _email;
        private readonly IEmailTemplateService _templates;
        private readonly ILocalizationService _l;
        private readonly IConfiguration _configuration;
        private readonly ILogger<DeveloperRequestService> _logger;

        public DeveloperRequestService(IUnitOfWork unitOfWork, IEmailService email, IEmailTemplateService templates,
            ILocalizationService localization, IConfiguration configuration, ILogger<DeveloperRequestService> logger)
        {
            _unitOfWork = unitOfWork;
            _email = email;
            _templates = templates;
            _l = localization;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<DeveloperRequest?> CreateAsync(string topic, string? details, string? requestedById, string requestedBy)
        {
            var text = details?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length > IDeveloperRequestService.MaxLength)
                return null;

            var request = new DeveloperRequest
            {
                Topic = topic,
                Details = text,
                RequestedById = requestedById,
                RequestedBy = string.IsNullOrWhiteSpace(requestedBy) ? "?" : requestedBy.Trim()[..Math.Min(requestedBy.Trim().Length, 256)],
                CreatedAt = DateTime.UtcNow,
            };
            await _unitOfWork.Repository<DeveloperRequest>().AddAsync(request);
            await _unitOfWork.SaveChangesAsync();

            await TellDeveloperAsync(request);
            return request;
        }

        public async Task<IReadOnlyList<DeveloperRequest>> ListAsync(string? topic = null, int take = 100)
        {
            var query = _unitOfWork.Repository<DeveloperRequest>().Query().AsNoTracking();
            if (topic != null)
                query = query.Where(r => r.Topic == topic);
            return await query
                .OrderBy(r => r.DoneAt != null)
                .ThenByDescending(r => r.CreatedAt)
                .Take(take)
                .ToListAsync();
        }

        public Task<int> WaitingCountAsync() =>
            _unitOfWork.Repository<DeveloperRequest>().Query().CountAsync(r => r.DoneAt == null);

        public async Task<bool> MarkDoneAsync(int id)
        {
            var request = await _unitOfWork.Repository<DeveloperRequest>().GetByIdAsync(id);
            if (request == null || request.DoneAt != null)
                return false;
            request.DoneAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
            return true;
        }

        // In English: the developer reads the panel's English side
        private async Task TellDeveloperAsync(DeveloperRequest request)
        {
            var to = _configuration["Developer:Email"];
            if (string.IsNullOrWhiteSpace(to))
                to = _configuration["RootUser:Email"];
            if (string.IsNullOrWhiteSpace(to))
            {
                _logger.LogWarning("Developer request {Id} saved; no developer address to tell (Developer:Email)", request.Id);
                return;
            }

            try
            {
                var english = CultureInfo.GetCultureInfo("en-US");
                string T(string key) => _l.GetStringIn(key, english) ?? key;
                var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
                var mail = new NoticeMail
                {
                    Language = "en",
                    Title = T("DevRequest_MailTitle"),
                    Intro = string.Format(T("DevRequest_MailIntro"), request.RequestedBy),
                    Items = [new NoticeItem(T("DevRequest_MailWhat"), null,
                        request.Details.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))],
                    ButtonText = T("DevRequest_MailButton"),
                    ButtonUrl = $"{baseUrl}/AdminDeveloper/Requests",
                    Reason = T("DevRequest_MailReason"),
                };
                var body = mail.Render(await _templates.GetLocalizedTemplateAsync("Notice", "en"), baseUrl);
                await _email.SendEmailAsync(to, T("DevRequest_MailSubject"), body, null, EmailKinds.Developer);
            }
            catch (Exception ex)
            {
                // Saved already: the developer page shows it whatever happened to the e-mail
                _logger.LogError(ex, "Developer request {Id} saved, but the e-mail to the developer failed", request.Id);
            }
        }
    }
}
