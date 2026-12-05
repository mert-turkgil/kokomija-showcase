using Kokomija.Models.ViewModels.Layout;
using Kokomija.Services;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.ViewComponents
{
    /// <summary>Storefront footer: brand, newsletter, shop/help/account/contact links.</summary>
    public class SiteFooterViewComponent : ViewComponent
    {
        private readonly IStorefrontNavigationService _navigation;
        private readonly ICompanyProfileService _company;

        public SiteFooterViewComponent(IStorefrontNavigationService navigation, ICompanyProfileService company)
        {
            _navigation = navigation;
            _company = company;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            return View(new SiteFooterViewModel { Categories = await _navigation.GetAllCategoriesAsync(), Company = await _company.GetAsync() });
        }
    }
}
