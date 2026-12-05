using Kokomija.Services;

namespace Kokomija.BackgroundServices
{
    /// <summary>
    /// Once the app is up: the Stripe account check (test to live forgets the test ids), then the VAT rate, shipping rates, new
    /// products, the VIP coupons and coupons are brought to Stripe (<see cref="IStripeSync.RunAtStartAsync"/>). Stripe being down
    /// can't stop the shop from starting, and checkout doesn't need any of this to be finished (it sends inline prices). Set
    /// Stripe:SyncOnStartup to false to skip it.
    /// </summary>
    public class StripeStartupSync : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _configuration;
        private readonly ILogger<StripeStartupSync> _logger;

        public StripeStartupSync(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<StripeStartupSync> logger)
        {
            _scopes = scopes;
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_configuration.GetValue("Stripe:SyncOnStartup", true)) return;

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IStripeSync>().RunAtStartAsync(stoppingToken);
                _logger.LogInformation("Stripe startup sync finished");
            }
            catch (OperationCanceledException)
            {
                // The app is stopping
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Stripe startup sync failed; the shop keeps running");
            }
        }
    }
}
