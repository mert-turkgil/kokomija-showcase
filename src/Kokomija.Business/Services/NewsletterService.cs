using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>Who would get what: confirmed subscribers per topic, and customers with wishlist alerts on.</summary>
    public record NewsletterAudience(int Confirmed, int Discounts, int Products, int Articles, int WishlistAlerts)
    {
        public int For(NewsletterTopic topic) => topic switch
        {
            NewsletterTopic.Discounts => Discounts,
            NewsletterTopic.Products => Products,
            _ => Articles
        };
    }

    /// <summary>
    /// Newsletter announcements (<see cref="NewsletterIssue"/>): who a topic reaches, what the e-mail looks like, and
    /// sending it. Only confirmed subscribers who kept the topic on get it, each in their language and with their own
    /// link to change what they get or leave. Sending goes in subscription order and remembers where it stopped.
    /// </summary>
    public interface INewsletterService
    {
        Task<NewsletterAudience> AudienceAsync();

        /// <summary>The announcement as a subscriber in <paramref name="language"/> would get it.</summary>
        Task<string> RenderAsync(NewsletterIssue issue, string language, string? leaveUrl);

        /// <summary>Sends up to <paramref name="max"/> messages of the oldest announcement being sent; the number sent or refused.</summary>
        Task<int> SendNextAsync(int max, CancellationToken cancel = default);
    }

    public class NewsletterService : INewsletterService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEmailService _email;
        private readonly IEmailTemplateService _templates;
        private readonly ILocalizationService _localization;
        private readonly ShopLinks _links;
        private readonly ILogger<NewsletterService> _logger;

        public NewsletterService(IUnitOfWork unitOfWork, IEmailService email, IEmailTemplateService templates, ILocalizationService localization,
            ShopLinks links, ILogger<NewsletterService> logger)
        {
            _unitOfWork = unitOfWork;
            _email = email;
            _templates = templates;
            _localization = localization;
            _links = links;
            _logger = logger;
        }

        /// <summary>Confirmed, not unsubscribed, and this topic still on.</summary>
        public static IQueryable<NewsletterSubscription> Subscribers(IQueryable<NewsletterSubscription> all, NewsletterTopic topic)
        {
            var confirmed = all.Where(s => s.IsActive && s.ConfirmedAt != null);
            return topic switch
            {
                NewsletterTopic.Discounts => confirmed.Where(s => s.ReceiveDiscountNotifications),
                NewsletterTopic.Products => confirmed.Where(s => s.ReceiveNewProductNotifications),
                _ => confirmed.Where(s => s.ReceiveArticleNotifications)
            };
        }

        public async Task<NewsletterAudience> AudienceAsync()
        {
            var all = _unitOfWork.Repository<NewsletterSubscription>().Query();
            return new NewsletterAudience(
                await all.CountAsync(s => s.IsActive && s.ConfirmedAt != null),
                await Subscribers(all, NewsletterTopic.Discounts).CountAsync(),
                await Subscribers(all, NewsletterTopic.Products).CountAsync(),
                await Subscribers(all, NewsletterTopic.Articles).CountAsync(),
                await _unitOfWork.Repository<ApplicationUser>().Query().CountAsync(u => u.WishlistAlerts && u.EmailConfirmed));
        }

        public async Task<string> RenderAsync(NewsletterIssue issue, string language, string? leaveUrl)
        {
            string T(string key) => _localization.GetStringIn(key, NoticeMail.CultureOf(language)) ?? key;
            var english = language == "en";
            var mail = new NoticeMail
            {
                Language = language,
                Title = english ? issue.TitleEn : issue.TitlePl,
                Intro = english ? issue.TextEn : issue.TextPl,
                ImageUrl = string.IsNullOrEmpty(issue.Image) ? null : _links.Absolute(issue.Image),
                ButtonText = T("Notice_Button" + issue.Kind),
                ButtonUrl = _links.Absolute(english ? issue.LinkEn : issue.LinkPl),
                Reason = T("Notice_NewsletterReason"),
                LeaveText = leaveUrl == null ? null : T("Notice_NewsletterLeave"),
                LeaveUrl = leaveUrl
            };
            return mail.Render(await _templates.GetLocalizedTemplateAsync("Notice", language), _links.Base);
        }

        public async Task<int> SendNextAsync(int max, CancellationToken cancel = default)
        {
            var issue = await _unitOfWork.Repository<NewsletterIssue>().Query()
                .Where(i => i.Status == NewsletterIssueStatus.Sending)
                .OrderBy(i => i.QueuedAt)
                .FirstOrDefaultAsync(cancel);
            if (issue == null) return 0;

            var batch = await Subscribers(_unitOfWork.Repository<NewsletterSubscription>().Query(), issue.Topic)
                .Where(s => s.Id > issue.CursorId)
                .OrderBy(s => s.Id)
                .Take(max)
                .ToListAsync(cancel);
            if (batch.Count == 0)
            {
                issue.Status = NewsletterIssueStatus.Sent;
                issue.FinishedAt = DateTime.UtcNow;
                await _unitOfWork.SaveChangesAsync();
                _logger.LogInformation("Newsletter issue {Id} finished: {Sent} sent, {Failed} refused", issue.Id, issue.Sent, issue.Failed);
                return 0;
            }

            var userIds = batch.Where(s => s.UserId != null).Select(s => s.UserId!).Distinct().ToList();
            var languages = await _unitOfWork.Repository<ApplicationUser>().Query()
                .Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.PreferredLanguage })
                .ToDictionaryAsync(u => u.Id, u => u.PreferredLanguage, cancel);

            var handled = 0;
            foreach (var subscriber in batch)
            {
                cancel.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(subscriber.UnsubscribeToken))
                    subscriber.UnsubscribeToken = Guid.NewGuid().ToString("N");

                var language = NoticeMail.LanguageOf(subscriber.UserId != null && languages.TryGetValue(subscriber.UserId, out var chosen) ? chosen : null,
                    subscriber.Language);
                var token = Uri.EscapeDataString(subscriber.UnsubscribeToken);
                try
                {
                    var body = await RenderAsync(issue, language, _links.Absolute("/Newsletter/Unsubscribe?token=" + token));
                    await _email.SendMarketingAsync(subscriber.Email, language == "en" ? issue.TitleEn : issue.TitlePl, body,
                        EmailKinds.Newsletter, _links.Absolute("/Newsletter/OneClick?token=" + token));
                    issue.Sent++;
                }
                catch (Exception ex)
                {
                    // Recorded in the e-mail log with the server's words; the rest carry on
                    issue.Failed++;
                    _logger.LogWarning(ex, "Newsletter issue {Id} to subscription {Subscription} was refused", issue.Id, subscriber.Id);
                }

                // Saved after every message: a restart never sends the same one twice
                issue.CursorId = subscriber.Id;
                await _unitOfWork.SaveChangesAsync();
                handled++;
            }
            return handled;
        }
    }
}
