using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>
    /// The product card used on the home page, the listing, the product page, the wishlist and articles: photo (a second one on
    /// hover), pack size, price with the price per piece, colours, and quick add. Its model comes from IProductCardService, which
    /// a page with a list of cards fills in one go before rendering them.
    /// </summary>
    public class ProductCardViewComponent : ViewComponent
    {
        private readonly IProductCardService _cards;

        public ProductCardViewComponent(IProductCardService cards) => _cards = cards;

        public async Task<IViewComponentResult> InvokeAsync(int productId)
        {
            var model = await _cards.GetAsync(productId);
            return model == null ? Content(string.Empty) : View(model);
        }
    }
}
