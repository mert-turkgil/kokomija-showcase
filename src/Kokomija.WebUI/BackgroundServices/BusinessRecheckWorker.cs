using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;

namespace Kokomija.BackgroundServices;

/// <summary>
/// Once a day: asks the VAT register again about companies verified more than <c>NIPValidation:RecheckDays</c> ago
/// (30 by default; 0 turns this off). A company that has left the register, or is no longer an active or exempt VAT
/// payer, loses business prices and the Business role. A few a day, because the register allows the shop about 100
/// searches a day and customers need most of them.
/// </summary>
public class BusinessRecheckWorker : BackgroundService
{
    private const int PerRun = 15;
    private const string BusinessRole = "Business";

    private readonly ILogger<BusinessRecheckWorker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;

    public BusinessRecheckWorker(ILogger<BusinessRecheckWorker> logger, IServiceProvider serviceProvider, IConfiguration configuration)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _configuration = configuration;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var days = _configuration.GetValue("NIPValidation:RecheckDays", 30);
        if (days <= 0) return;

        await Task.Delay(TimeSpan.FromMinutes(25), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var nip = scope.ServiceProvider.GetRequiredService<INIPValidationService>();
                var report = await nip.RecheckAsync(PerRun, TimeSpan.FromDays(days));

                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                foreach (var id in report.LapsedUserIds)
                {
                    var user = await users.FindByIdAsync(id);
                    if (user != null && await users.IsInRoleAsync(user, BusinessRole)) await users.RemoveFromRoleAsync(user, BusinessRole);
                }
                if (report.Checked > 0)
                    _logger.LogInformation("Company re-check: {Checked} asked, {Lapsed} no longer verified", report.Checked, report.LapsedUserIds.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Company re-check failed");
            }

            await Task.Delay(TimeSpan.FromDays(1), stoppingToken);
        }
    }
}
