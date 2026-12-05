using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.BackgroundServices;

/// <summary>
/// Runs daily: the e-mail log keeps half a year (<see cref="EmailKinds.KeepFor"/>) and a failed e-mail's copy a week
/// (<see cref="EmailKinds.ResendWindow"/>); the Stripe event record keeps 30 days, as long as Stripe keeps the events
/// (<see cref="StripeEventRules.KeepFor"/>). Nothing keeps customers' messages or addresses longer than it helps anyone.
/// </summary>
public class LogCleanupWorker : BackgroundService
{
    private readonly ILogger<LogCleanupWorker> _logger;
    private readonly IServiceScopeFactory _scopes;

    public LogCleanupWorker(ILogger<LogCleanupWorker> logger, IServiceScopeFactory scopes)
    {
        _logger = logger;
        _scopes = scopes;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Log cleanup failed; it runs again tomorrow");
            }

            await Task.Delay(TimeSpan.FromDays(1), stoppingToken);
        }
    }

    private async Task CleanAsync(CancellationToken cancel)
    {
        using var scope = _scopes.CreateScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var now = DateTime.UtcNow;
        var keepFrom = now - EmailKinds.KeepFor;
        var copiesFrom = now - EmailKinds.ResendWindow;

        var mails = await unitOfWork.Repository<EmailLog>().Query()
            .Where(e => e.CreatedAt < keepFrom)
            .ExecuteDeleteAsync(cancel);
        var copies = await unitOfWork.Repository<EmailLog>().Query()
            .Where(e => e.Body != null && e.CreatedAt < copiesFrom)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.Body, (string?)null), cancel);
        var eventsFrom = now - StripeEventRules.KeepFor;
        var events = await unitOfWork.Repository<StripeEvent>().Query()
            .Where(e => e.ReceivedAt < eventsFrom)
            .ExecuteDeleteAsync(cancel);

        var actionsFrom = now - StaffActionRules.KeepFor;
        var actions = await unitOfWork.Repository<StaffAction>().Query()
            .Where(a => a.At < actionsFrom)
            .ExecuteDeleteAsync(cancel);

        _logger.LogInformation("Log cleanup: {Mails} e-mail rows past half a year, {Events} Stripe events past 30 days and {Actions} team actions past a year removed, {Copies} failed e-mail copies cleared",
            mails, events, actions, copies);
    }
}
