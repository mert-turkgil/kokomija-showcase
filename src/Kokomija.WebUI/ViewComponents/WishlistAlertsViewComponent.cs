using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>
    /// The wishlist page's switch for wishlist alerts (e-mail when something on the list gets cheaper or a coupon covers
    /// it). Its own component, so the account pages' controller doesn't change. The switch posts to WishlistController.Alerts.
    /// </summary>
    public class WishlistAlertsViewComponent : ViewComponent
    {
        private readonly IUnitOfWork _unitOfWork;

        public WishlistAlertsViewComponent(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var userId = UserClaimsPrincipal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
                return Content(string.Empty);

            var user = await _unitOfWork.Repository<ApplicationUser>().FirstOrDefaultAsync(u => u.Id == userId);
            return View(new WishlistAlertsViewModel(user?.WishlistAlerts == true, user?.EmailConfirmed == true,
                TempData["WishlistAlertsNotice"] as string));
        }
    }

    public record WishlistAlertsViewModel(bool On, bool EmailConfirmed, string? Notice);
}
