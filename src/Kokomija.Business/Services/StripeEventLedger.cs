using System.Security.Cryptography;
using System.Text;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>What to do with a delivered event.</summary>
    public enum StripeEventStart
    {
        /// <summary>Run it: it is new, or its last run failed or was cut short.</summary>
        Run,
        /// <summary>It already ran (or the shop does nothing with it): answer Stripe 200 and do nothing.</summary>
        AlreadyDone,
        /// <summary>Another delivery of it is running right now: answer 409, Stripe tries again later.</summary>
        InProgress
    }

    /// <summary>When an event may run again. Kept apart from the database so it can be tested.</summary>
    public static class StripeEventRules
    {
        /// <summary>A run that started this long ago and never finished was cut short (the app stopped).</summary>
        public static readonly TimeSpan Stale = TimeSpan.FromMinutes(5);

        /// <summary>
        /// How long an event's record is kept: as long as Stripe keeps the event itself. Stripe retries a delivery for three
        /// days, so a month still stops every repeat; an older event can't be fetched to run again, and Stripe's Dashboard
        /// shows everything older.
        /// </summary>
        public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

        /// <summary>The page lists the newest this many; the rest are in Stripe's Dashboard.</summary>
        public const int Shown = 30;

        public static StripeEventStart Decide(StripeEventStatus status, DateTime? lastAttemptAt, DateTime now) => status switch
        {
            StripeEventStatus.Processed or StripeEventStatus.Ignored => StripeEventStart.AlreadyDone,
            StripeEventStatus.Failed => StripeEventStart.Run,
            _ => lastAttemptAt.HasValue && now - lastAttemptAt.Value < Stale ? StripeEventStart.InProgress : StripeEventStart.Run
        };

        public static string Hash(string body) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body ?? string.Empty))).ToLowerInvariant();

        /// <summary>An error worth reading in a table: one line, not a stack trace.</summary>
        public static string Short(string? error, int length = 2000)
        {
            var line = (error ?? string.Empty).ReplaceLineEndings(" ").Trim();
            return line.Length > length ? line[..(length - 1)] + "…" : line;
        }
    }

    /// <summary>
    /// The record of Stripe's webhook events (<see cref="StripeEvent"/>). The webhook writes an event here before it runs
    /// anything, so one event runs once however often Stripe delivers it, and marks how it ended. Every call uses its own
    /// database scope: an event that failed halfway may leave half-made changes in the request's context, and marking
    /// it failed must not save them.
    /// </summary>
    public interface IStripeEventLedger
    {
        Task<StripeEventStart> BeginAsync(string eventId, string type, string? objectId, bool liveMode, string payloadHash);

        /// <summary>Done: <paramref name="handled"/> false when the shop does nothing with this kind of event.</summary>
        Task FinishAsync(string eventId, bool handled);

        Task FailAsync(string eventId, string error);
    }

    public class StripeEventLedger : IStripeEventLedger
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<StripeEventLedger> _logger;

        public StripeEventLedger(IServiceScopeFactory scopes, ILogger<StripeEventLedger> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        public async Task<StripeEventStart> BeginAsync(string eventId, string type, string? objectId, bool liveMode, string payloadHash)
        {
            var now = DateTime.UtcNow;

            // A repeat delivery is common (Stripe retries, Root's run again): look first, so the database isn't asked to
            // break its key and the app's log isn't filled with errors. The key still decides when two arrive at once.
            var seen = await ClaimExistingAsync(eventId, now);
            if (seen != null)
                return seen.Value;

            try
            {
                using var scope = _scopes.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await unitOfWork.Repository<StripeEvent>().AddAsync(new StripeEvent
                {
                    EventId = eventId,
                    Type = type,
                    ObjectId = objectId,
                    LiveMode = liveMode,
                    ReceivedAt = now,
                    LastAttemptAt = now,
                    Attempts = 1,
                    Status = StripeEventStatus.Received,
                    PayloadHash = payloadHash
                });
                await unitOfWork.SaveChangesAsync();
                return StripeEventStart.Run;
            }
            catch (Exception insertError)
            {
                // Another delivery wrote it a moment ago: the event id is the key, so read what that one left
                return await ClaimExistingAsync(eventId, now)
                    ?? throw new InvalidOperationException($"Stripe event {eventId} could not be recorded", insertError);
            }
        }

        // The event's row if it exists: whether it may run now, and if so the run is claimed (try counted). Null when new.
        private async Task<StripeEventStart?> ClaimExistingAsync(string eventId, DateTime now)
        {
            using var scope = _scopes.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var row = await unitOfWork.Repository<StripeEvent>().FirstOrDefaultAsync(e => e.EventId == eventId);
            if (row == null)
                return null;

            var decision = StripeEventRules.Decide(row.Status, row.LastAttemptAt, now);
            if (decision != StripeEventStart.Run)
                return decision;

            row.Status = StripeEventStatus.Received;
            row.Attempts++;
            row.LastAttemptAt = now;
            await unitOfWork.SaveChangesAsync();
            _logger.LogInformation("Stripe event {EventId} ({Type}) runs again, try {Attempts}", eventId, row.Type, row.Attempts);
            return StripeEventStart.Run;
        }

        public Task FinishAsync(string eventId, bool handled) => UpdateAsync(eventId, row =>
        {
            row.Status = handled ? StripeEventStatus.Processed : StripeEventStatus.Ignored;
            row.ProcessedAt = DateTime.UtcNow;
            row.LastError = null;
        });

        public Task FailAsync(string eventId, string error) => UpdateAsync(eventId, row =>
        {
            row.Status = StripeEventStatus.Failed;
            row.LastError = StripeEventRules.Short(error);
        });

        private async Task UpdateAsync(string eventId, Action<StripeEvent> change)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var row = await unitOfWork.Repository<StripeEvent>().FirstOrDefaultAsync(e => e.EventId == eventId);
                if (row == null)
                    return;
                change(row);
                await unitOfWork.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                // The record is for people; what happened to the order has already happened
                _logger.LogError(ex, "Could not record how Stripe event {EventId} ended", eventId);
            }
        }
    }
}
