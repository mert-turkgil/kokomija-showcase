using Kokomija.Services.Carriers;

namespace Kokomija.BackgroundServices;

/// <summary>
/// Every two minutes, while <c>Shipping:AutoLabels</c> is on: asks carriers for the labels of newly paid orders, collects
/// the numbers and files, and moves orders along with their parcels (IShipmentLabelService). Off by default: then this
/// worker does nothing and every label is made by hand, as before.
/// </summary>
public class ShipmentLabelWorker : BackgroundService
{
    private readonly ILogger<ShipmentLabelWorker> _logger;
    private readonly IServiceProvider _serviceProvider;

    public ShipmentLabelWorker(ILogger<ShipmentLabelWorker> logger, IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var labels = scope.ServiceProvider.GetRequiredService<IShipmentLabelService>();
                // Off does nothing; Button follows the labels staff asked for; Automatic also asks for newly paid orders
                var round = await labels.RunAsync(stoppingToken);
                if (round.Asked + round.Ready + round.ByHand + round.Moved > 0)
                    _logger.LogInformation("Carrier labels: {Asked} asked, {Ready} ready, {ByHand} by hand, {Moved} orders moved", round.Asked, round.Ready, round.ByHand, round.Moved);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Carrier label round failed");
            }

            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        }
    }
}
