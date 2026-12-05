using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <param name="Key">Texts live in resx as AdminSetup_{Key}_Title, _Hint and _Done.</param>
    /// <param name="Count">A number the hint shows, such as products still without a photo.</param>
    public record SetupStep(string Key, bool Done, bool Optional, string Controller, string Action, int Count = 0);

    /// <summary>What a new shop still needs before customers see it at its best. The list goes once every required step is done.</summary>
    public record AdminSetup(IReadOnlyList<SetupStep> Steps)
    {
        public int Required => Steps.Count(s => !s.Optional);
        public int Done => Steps.Count(s => !s.Optional && s.Done);
        public bool Finished => Done == Required;
    }

    public interface IAdminSetupService
    {
        Task<AdminSetup> GetAsync();
    }

    /// <summary>
    /// The dashboard's first steps, each read from what the shop really has: nothing is ticked by hand, so a step can't be
    /// marked done while customers still miss it.
    /// </summary>
    public class AdminSetupService : IAdminSetupService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ICompanyProfileService _company;
        private readonly IHomeDoorsService _doors;
        private readonly IPhotoCatalog _photos;

        public AdminSetupService(IUnitOfWork unitOfWork, ICompanyProfileService company, IHomeDoorsService doors, IPhotoCatalog photos)
        {
            _unitOfWork = unitOfWork;
            _company = company;
            _doors = doors;
            _photos = photos;
        }

        public async Task<AdminSetup> GetAsync()
        {
            var steps = new List<SetupStep>
            {
                new("company", (await _company.GetAsync()).Missing.Count == 0, false, "AdminCompany", "Index"),
                new("delivery", await _unitOfWork.Repository<ShippingRate>().AnyAsync(r => r.IsActive && (r.CountryCode == null || r.CountryCode == "PL")), false, "AdminShipping", "Index")
            };

            // The two wardrobes on the home page: they always hold at least one 3D object, so a photo beside it is a nice-to-have
            var doors = await _doors.GetAsync();
            steps.Add(new("doors", doors.Count == 2 && doors.All(d => _photos.Existing(d.ImageUrl) != null), true, "AdminBanner", "Doors"));

            // Only the photo addresses of each active product, checked through the photo catalog (remembered, no disk read per
            // photo): it used to load every product with its photos and look each file up, slow with thousands of products
            var photos = await _unitOfWork.Products.Query()
                .AsNoTracking()
                .Where(p => p.IsActive)
                .Select(p => p.Images.Select(i => i.ImageUrl).ToList())
                .ToListAsync();
            if (photos.Count == 0)
            {
                steps.Add(new("product", false, false, "AdminNewProduct", "Index"));
            }
            else
            {
                var withoutPhoto = photos.Count(urls => !urls.Any(url => _photos.Existing(url) != null));
                steps.Add(new("photos", withoutPhoto == 0, false, "AdminProduct", "Index", withoutPhoto));
            }

            var now = DateTime.UtcNow;
            steps.Add(new("coupon", await _unitOfWork.Coupons.AnyAsync(c => c.IsActive && (c.ValidUntil == null || c.ValidUntil > now)), true, "AdminCoupons", "Index"));

            return new AdminSetup(steps);
        }
    }
}
