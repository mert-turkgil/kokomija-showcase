using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>
    /// The texts staff changed in Admin → Translations (WordingOverride rows), kept in memory for LocalizationService, which reads
    /// them before the resx files: a deploy uploads the repository's resx and would undo a change written there. Read once, then
    /// again after every change from the panel.
    /// </summary>
    public interface IWordingOverrides
    {
        /// <summary>The changed text, or null when the resx file's own text stands.</summary>
        string? Find(string resourceFile, string culture, string key);

        /// <summary>The keys of a group that have a changed text in any language.</summary>
        IReadOnlySet<string> ChangedKeys(string resourceFile);

        Task SetAsync(string resourceFile, string key, string culture, string value, string? by);

        /// <summary>Back to the resx file's own text, in both languages.</summary>
        Task RemoveAsync(string resourceFile, string key);
    }

    public sealed class WordingOverrides : IWordingOverrides
    {
        /// <summary>LocalizationService's short names → the resx group (Admin → Translations' file).</summary>
        public static string FileOf(string resourceName) => resourceName switch
        {
            "Footer" => "FooterResources",
            "FAQ" => "FAQResources",
            "Cookie" => "CookieResources",
            "Cart" => "CartResources",
            "Carousel" or "Home" or "Product" or "Account" or "Navigation" or "Common" or "Wishlist" or "Review" => "CommonResources",
            _ => "SharedResources",
        };

        private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<WordingOverrides> _logger;
        private readonly object _gate = new();
        private Dictionary<(string File, string Culture, string Key), string>? _texts;
        private DateTime _failedAt = DateTime.MinValue;

        public WordingOverrides(IServiceScopeFactory scopes, ILogger<WordingOverrides> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        public string? Find(string resourceFile, string culture, string key) =>
            Texts().TryGetValue((resourceFile, culture, key), out var value) ? value : null;

        public IReadOnlySet<string> ChangedKeys(string resourceFile) =>
            Texts().Keys.Where(k => k.File == resourceFile).Select(k => k.Key).ToHashSet(StringComparer.Ordinal);

        public async Task SetAsync(string resourceFile, string key, string culture, string value, string? by)
        {
            using var scope = _scopes.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var rows = unitOfWork.Repository<WordingOverride>();
            var row = await rows.FirstOrDefaultAsync(o => o.ResourceFile == resourceFile && o.Key == key && o.Culture == culture);
            if (row == null)
                await rows.AddAsync(new WordingOverride { ResourceFile = resourceFile, Key = key, Culture = culture, Value = value, UpdatedBy = by });
            else
            {
                row.Value = value;
                row.UpdatedAt = DateTime.UtcNow;
                row.UpdatedBy = by;
            }
            await unitOfWork.SaveChangesAsync();
            Reload();
        }

        public async Task RemoveAsync(string resourceFile, string key)
        {
            using var scope = _scopes.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var rows = unitOfWork.Repository<WordingOverride>();
            rows.RemoveRange(await rows.FindAsync(o => o.ResourceFile == resourceFile && o.Key == key));
            await unitOfWork.SaveChangesAsync();
            Reload();
        }

        private void Reload()
        {
            lock (_gate) _texts = null;
        }

        // Read on first use; a database that can't be read (a deploy in progress) leaves the resx texts and is tried again a minute later
        private Dictionary<(string File, string Culture, string Key), string> Texts()
        {
            var texts = _texts;
            if (texts != null) return texts;
            lock (_gate)
            {
                if (_texts != null) return _texts;
                if (DateTime.UtcNow - _failedAt < RetryAfter) return new();
                try
                {
                    using var scope = _scopes.CreateScope();
                    _texts = scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Repository<WordingOverride>().Query().AsNoTracking()
                        .ToList()
                        .ToDictionary(o => (o.ResourceFile, o.Culture, o.Key), o => o.Value);
                    return _texts;
                }
                catch (Exception ex)
                {
                    _failedAt = DateTime.UtcNow;
                    _logger.LogWarning(ex, "The texts changed in the panel could not be read; the resx texts stand for now");
                    return new();
                }
            }
        }
    }
}
