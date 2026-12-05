using Kokomija.Services;

namespace Kokomija.BackgroundServices;

/// <summary>Once an hour: wishlist alerts for the customers who switched them on (<see cref="IWishlistAlertService"/>).</summary>
public class WishlistAlertWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<WishlistAlertWorker> _logger;
    private readonly TimeSpan _firstRun;

    public WishlistAlertWorker(IServiceScopeFactory scopes, ILogger<WishlistAlertWorker> logger, IConfiguration configuration)
    {
        _scopes = scopes;
        _logger = logger;
        // Ten minutes after start by default; a test run sets Notifications:FirstRunMinutes to see it at once
        _firstRun = TimeSpan.FromMinutes(configuration.GetValue("Notifications:FirstRunMinutes", 10.0));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(_firstRun, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var sent = await scope.ServiceProvider.GetRequiredService<IWishlistAlertService>().RunAsync(stoppingToken);
                if (sent > 0)
                    _logger.LogInformation("Wishlist alerts: {Sent} e-mails sent", sent);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Wishlist alerts failed; they run again in an hour");
            }

            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }
}

/// <summary>
/// Sends the newsletter announcement staff released (<see cref="INewsletterService"/>), a small batch every half
/// minute: gentle on the mail server, and a restart carries on where it stopped. Idle when nothing is being sent.
/// </summary>
public class NewsletterWorker : BackgroundService
{
    private const int Batch = 20;

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NewsletterWorker> _logger;

    public NewsletterWorker(IServiceScopeFactory scopes, ILogger<NewsletterWorker> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<INewsletterService>().SendNextAsync(Batch, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Newsletter sending failed; it tries again shortly");
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }
}
