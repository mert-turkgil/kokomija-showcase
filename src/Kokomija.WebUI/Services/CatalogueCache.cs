using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;

namespace Kokomija.Services
{
    /// <summary>
    /// What every shop page reads from the catalogue and nobody changes between staff saves (the menu, the listing's index,
    /// the free-delivery offer), kept in memory instead of asked of the database on each visit. Whatever is kept carries the
    /// catalogue's version: any save that touches the catalogue (<see cref="CatalogueChangeInterceptor"/>) moves the version on,
    /// so the next visit reads afresh. Ten minutes is the most anything is kept, for changes made outside the shop's code.
    /// Only view models and plain records are kept, never tracked entities.
    /// </summary>
    public interface ICatalogueCache
    {
        long Version { get; }

        /// <summary>Something in the catalogue changed: everything kept is read again on its next use.</summary>
        void Changed();

        Task<T> GetAsync<T>(string key, Func<Task<T>> load);
    }

    public sealed class CatalogueCache : ICatalogueCache
    {
        private static readonly TimeSpan KeepAtMost = TimeSpan.FromMinutes(10);

        private readonly IMemoryCache _cache;
        // One reader per value: visitors arriving together after a change wait for the first one's read instead of each reading
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _reading = new();
        private long _version = 1;

        public CatalogueCache(IMemoryCache cache) => _cache = cache;

        public long Version => Interlocked.Read(ref _version);

        public void Changed() => Interlocked.Increment(ref _version);

        public async Task<T> GetAsync<T>(string key, Func<Task<T>> load)
        {
            var versioned = $"catalogue:{Version}:{key}";
            if (_cache.TryGetValue(versioned, out T? kept) && kept is not null)
                return kept;

            var gate = _reading.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            try
            {
                if (_cache.TryGetValue(versioned, out kept) && kept is not null)
                    return kept;
                var value = await load();
                _cache.Set(versioned, value, KeepAtMost);
                return value;
            }
            finally
            {
                gate.Release();
            }
        }
    }

    /// <summary>
    /// Moves the catalogue's version on after a save that touched what shop pages read: products, their variants, photos and
    /// wording, categories, sizes, colours, delivery rates, coupons, promotions and site settings (the home doors). A variant whose only change
    /// is its stock (every order) leaves it alone: no page kept here shows stock.
    /// </summary>
    public sealed class CatalogueChangeInterceptor : SaveChangesInterceptor
    {
        private static readonly HashSet<Type> Watched =
        [
            typeof(Product), typeof(ProductVariant), typeof(ProductTranslation), typeof(ProductImage),
            typeof(Category), typeof(CategoryTranslation), typeof(Size), typeof(Color),
            typeof(ShippingRate), typeof(Coupon), typeof(SiteSetting), typeof(Promotion), typeof(PromotionProduct),
        ];

        private static readonly HashSet<string> StockOnly = ["StockQuantity", "UpdatedAt"];

        private static readonly object Marked = new();

        private readonly ICatalogueCache _catalogue;
        // The contexts whose save in progress touches the catalogue (one interceptor serves every context)
        private readonly ConditionalWeakTable<DbContext, object> _pending = new();

        public CatalogueChangeInterceptor(ICatalogueCache catalogue) => _catalogue = catalogue;

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Note(eventData.Context);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Note(eventData.Context);
            return ValueTask.FromResult(result);
        }

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            Apply(eventData.Context);
            return result;
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Apply(eventData.Context);
            return ValueTask.FromResult(result);
        }

        public override void SaveChangesFailed(DbContextErrorEventData eventData) => Forget(eventData.Context);

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            Forget(eventData.Context);
            return Task.CompletedTask;
        }

        private void Note(DbContext? context)
        {
            if (context != null && context.ChangeTracker.Entries().Any(Touches))
                _pending.AddOrUpdate(context, Marked);
        }

        private void Apply(DbContext? context)
        {
            if (context == null || !_pending.Remove(context)) return;
            _catalogue.Changed();
        }

        private void Forget(DbContext? context)
        {
            if (context != null) _pending.Remove(context);
        }

        /// <summary>Whether a saved entry changes what the shop's pages show (public for the tests).</summary>
        public static bool Touches(EntityEntry entry)
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                return false;
            if (!Watched.Contains(entry.Metadata.ClrType))
                return false;
            if (entry.State == EntityState.Modified && entry.Entity is ProductVariant)
                return entry.Properties.Any(p => p.IsModified && !StockOnly.Contains(p.Metadata.Name));
            return true;
        }
    }
}
