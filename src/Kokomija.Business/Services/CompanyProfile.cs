using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Services
{
    /// <summary>
    /// The shop's own company details, typed in by the owner (Admin → Dane firmy). Nothing here is ever made up: a page
    /// shows what is filled in and leaves the rest out, and the dashboard says what's missing.
    /// </summary>
    public record CompanyProfile
    {
        public string? LegalName { get; init; }
        public string? Address { get; init; }
        public string? Nip { get; init; }
        public string? Regon { get; init; }
        public string? Krs { get; init; }
        public string? ShareCapital { get; init; }
        public string? Phone { get; init; }
        public string? ReturnsAddress { get; init; }

        /// <summary>Where parcels go back to: the company's address unless a separate one is set.</summary>
        public string? ReturnsTo => string.IsNullOrWhiteSpace(ReturnsAddress) ? Address : ReturnsAddress;

        /// <summary>The name for pages and documents. Until the owner fills it in, only the brand: never a guessed company form.</summary>
        public string DisplayName => string.IsNullOrWhiteSpace(LegalName) ? "Kokomija" : LegalName;

        /// <summary>What a shop must state about itself. Labels live in resx as AdminCompany_{name}.</summary>
        public IReadOnlyList<string> Missing
        {
            get
            {
                var missing = new List<string>();
                if (string.IsNullOrWhiteSpace(LegalName)) missing.Add(nameof(LegalName));
                if (string.IsNullOrWhiteSpace(Address)) missing.Add(nameof(Address));
                if (string.IsNullOrWhiteSpace(Nip)) missing.Add(nameof(Nip));
                if (string.IsNullOrWhiteSpace(Phone)) missing.Add(nameof(Phone));
                return missing;
            }
        }
    }

    public interface ICompanyProfileService
    {
        Task<CompanyProfile> GetAsync();
        Task SaveAsync(CompanyProfile profile);
    }

    public class CompanyProfileService : ICompanyProfileService
    {
        private const string Category = "Company";
        private const string CacheKey = "company-profile";

        private readonly IUnitOfWork _unitOfWork;
        private readonly IMemoryCache _cache;

        public CompanyProfileService(IUnitOfWork unitOfWork, IMemoryCache cache)
        {
            _unitOfWork = unitOfWork;
            _cache = cache;
        }

        // Every shop page reads this for the footer. A saved change clears it at once.
        public async Task<CompanyProfile> GetAsync()
        {
            if (_cache.TryGetValue(CacheKey, out CompanyProfile? cached) && cached != null)
                return cached;

            var rows = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == Category)).ToDictionary(s => s.Key, s => s.Value);
            string? Read(string name) => rows.TryGetValue(KeyFor(name), out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

            var profile = new CompanyProfile
            {
                LegalName = Read(nameof(CompanyProfile.LegalName)),
                Address = Read(nameof(CompanyProfile.Address)),
                Nip = Read(nameof(CompanyProfile.Nip)),
                Regon = Read(nameof(CompanyProfile.Regon)),
                Krs = Read(nameof(CompanyProfile.Krs)),
                ShareCapital = Read(nameof(CompanyProfile.ShareCapital)),
                Phone = Read(nameof(CompanyProfile.Phone)),
                ReturnsAddress = Read(nameof(CompanyProfile.ReturnsAddress))
            };

            _cache.Set(CacheKey, profile, TimeSpan.FromMinutes(10));
            return profile;
        }

        public async Task SaveAsync(CompanyProfile profile)
        {
            var rows = (await _unitOfWork.SiteSettings.FindAsync(s => s.Category == Category)).ToDictionary(s => s.Key);

            async Task Write(string name, string? value)
            {
                var key = KeyFor(name);
                if (rows.TryGetValue(key, out var row))
                    row.Value = value?.Trim() ?? string.Empty;
                else
                    await _unitOfWork.SiteSettings.AddAsync(new SiteSetting { Key = key, Value = value?.Trim() ?? string.Empty, Category = Category });
            }

            await Write(nameof(CompanyProfile.LegalName), profile.LegalName);
            await Write(nameof(CompanyProfile.Address), profile.Address);
            await Write(nameof(CompanyProfile.Nip), profile.Nip);
            await Write(nameof(CompanyProfile.Regon), profile.Regon);
            await Write(nameof(CompanyProfile.Krs), profile.Krs);
            await Write(nameof(CompanyProfile.ShareCapital), profile.ShareCapital);
            await Write(nameof(CompanyProfile.Phone), profile.Phone);
            await Write(nameof(CompanyProfile.ReturnsAddress), profile.ReturnsAddress);

            await _unitOfWork.SaveChangesAsync();
            _cache.Remove(CacheKey);
        }

        private static string KeyFor(string name) => $"Company.{name}";
    }
}
