using Kokomija.Services;

namespace Kokomija.BackgroundServices;

/// <summary>
/// Once a day (first 20 minutes after start): tells the shop by e-mail when a product runs low or out, only when something new is
/// on the list (LowStockAlert). The dashboard shows the same list at any time.
/// </summary>
public class LowStockWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<LowStockWorker> _logger;

    public LowStockWorker(IServiceProvider services, ILogger<LowStockWorker> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ILowStockAlert>().RunAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The low-stock check failed");
            }
            await Task.Delay(TimeSpan.FromDays(1), stoppingToken);
        }
    }
}
