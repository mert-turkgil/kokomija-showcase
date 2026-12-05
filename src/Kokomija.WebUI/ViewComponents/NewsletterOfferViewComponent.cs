using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>
    /// After staff save a coupon for everyone or a promotion, publish an article or publish a product: the offer to tell newsletter
    /// subscribers about it, with how many would get it. Only an offer: nothing goes out until staff press Send on the
    /// Newsletter page. Shows nothing when nobody would get it.
    /// </summary>
    public class NewsletterOfferViewComponent : ViewComponent
    {
        private readonly INewsletterService _newsletter;

        public NewsletterOfferViewComponent(INewsletterService newsletter)
        {
            _newsletter = newsletter;
        }

        /// <param name="kind">What was saved.</param>
        /// <param name="id">Its id.</param>
        public async Task<IViewComponentResult> InvokeAsync(NewsletterKind kind, int id)
        {
            var topic = kind switch
            {
                NewsletterKind.Coupon or NewsletterKind.Promotion => NewsletterTopic.Discounts,
                NewsletterKind.Product => NewsletterTopic.Products,
                _ => NewsletterTopic.Articles
            };
            var recipients = (await _newsletter.AudienceAsync()).For(topic);
            return recipients == 0 ? Content(string.Empty) : View(new NewsletterOfferViewModel(kind, id, recipients));
        }
    }

    public record NewsletterOfferViewModel(NewsletterKind Kind, int Id, int Recipients);
}
