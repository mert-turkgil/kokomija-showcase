using System.Security.Claims;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kokomija.Services
{
    /// <summary>
    /// Writes a StockChange for every size and colour whose stock a save changes, in the same save, so no path can forget it: an
    /// order (the new order in the save), a cancellation (the order turned cancelled), a return (the return request in the save),
    /// a change in the panel (who, from the signed-in staff member). A new product's first stock starts its history; a bulk change with raw SQL or
    /// ExecuteUpdate bypasses it, as it bypasses the catalogue cache.
    /// </summary>
    public sealed class StockHistoryInterceptor : SaveChangesInterceptor
    {
        private readonly IHttpContextAccessor _http;

        public StockHistoryInterceptor(IHttpContextAccessor http) => _http = http;

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Record(eventData.Context);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(eventData.Context);
            return ValueTask.FromResult(result);
        }

        private void Record(DbContext? context)
        {
            if (context == null) return;
            var now = DateTime.UtcNow;
            // Only stock that changes: a new product's first stock is where its history starts, not a change
            var changed = context.ChangeTracker.Entries<ProductVariant>()
                .Where(e => e.State == EntityState.Modified)
                .Select(e => (Entry: e, Stock: e.Property(v => v.StockQuantity)))
                .Where(x => x.Stock.IsModified && x.Stock.OriginalValue is int before && before != x.Stock.CurrentValue)
                .ToList();
            if (changed.Count == 0) return;

            var (source, reference) = Why(context);
            foreach (var (entry, stock) in changed)
            {
                context.Add(new StockChange
                {
                    ProductVariantId = entry.Entity.Id,
                    ProductId = entry.Entity.ProductId,
                    OldQuantity = (int)stock.OriginalValue!,
                    NewQuantity = stock.CurrentValue,
                    ChangedAt = now,
                    Source = source,
                    Reference = reference,
                });
            }
        }

        // What the same save holds tells why; otherwise who is signed in
        private (string Source, string? Reference) Why(DbContext context)
        {
            var order = context.ChangeTracker.Entries<Order>().FirstOrDefault(e => e.State is EntityState.Added or EntityState.Modified);
            if (order?.State == EntityState.Added) return (StockSources.Order, order.Entity.OrderNumber);

            var returned = context.ChangeTracker.Entries<ReturnRequest>().FirstOrDefault(e => e.State == EntityState.Modified);
            if (returned != null) return (StockSources.Return, order?.Entity.OrderNumber ?? "#" + returned.Entity.Id);

            if (order != null && order.Entity.OrderStatus == "cancelled") return (StockSources.Cancel, order.Entity.OrderNumber);

            var user = _http.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated == true)
                return (StockSources.Panel, user.FindFirstValue(ClaimTypes.Email) ?? user.Identity.Name);
            return (StockSources.System, order?.Entity.OrderNumber);
        }
    }
}
