using Kokomija.Data.Abstract;
using Kokomija.Models.ViewModels.Account;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>The brand panel of the sign-in and sign-up pages: the woven 3D fabric and the shop's real benefits.</summary>
    public class AuthBrandViewComponent : ViewComponent
    {
        private readonly IStorefrontNavigationService _navigation;
        private readonly IUnitOfWork _unitOfWork;

        public AuthBrandViewComponent(IStorefrontNavigationService navigation, IUnitOfWork unitOfWork)
        {
            _navigation = navigation;
            _unitOfWork = unitOfWork;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var packSizes = (await _unitOfWork.Products.FindAsync(p => p.IsActive && p.PackSize > 1))
                .Select(p => p.PackSize)
                .Distinct()
                .Order()
                .ToList();

            return View(new AuthBrandViewModel
            {
                FreeShippingFrom = (await _navigation.GetFreeShippingOfferAsync())?.Threshold,
                PackSizes = packSizes,
                VipMinDiscount = VipTiers.Ladder.Min(t => t.Discount),
                VipMaxDiscount = VipTiers.Ladder.Max(t => t.Discount),
            });
        }
    }
}
