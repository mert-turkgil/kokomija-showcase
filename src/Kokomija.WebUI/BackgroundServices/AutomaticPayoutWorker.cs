using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.EntityFrameworkCore;
using Stripe;

namespace Kokomija.BackgroundServices;

/// <summary>
/// Background service that automatically processes developer payouts based on configured schedule
/// Payout frequency options: Daily, Weekly, BiWeekly, Monthly
/// Only processes payouts if balance meets minimum threshold
/// </summary>
public class AutomaticPayoutWorker : BackgroundService
{
    private readonly ILogger<AutomaticPayoutWorker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;

    public AutomaticPayoutWorker(
        ILogger<AutomaticPayoutWorker> logger,
        IServiceProvider serviceProvider,
        IConfiguration configuration)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _configuration = configuration;
    }

    /// <summary>How long the worker lets the app start before its first check.</summary>
    protected virtual TimeSpan FirstWait => TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Automatic Payout Worker started - will check daily for scheduled payouts");

        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopped during the first wait or the wait for midnight (a deploy or a restart): not an error either
        }

        _logger.LogInformation("Automatic Payout Worker stopped");
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        // Wait 5 minutes before first run to let the app fully start
        await Task.Delay(FirstWait, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                _logger.LogInformation("Checking for automatic payouts at: {Time}", now);

                using (var scope = _serviceProvider.CreateScope())
                {
                    var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                    var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

                    // Get commission settings
                    var allSettings = await unitOfWork.Repository<CommissionSettings>().GetAllAsync();
                    var commissionSettings = allSettings.FirstOrDefault();

                    if (commissionSettings == null || !commissionSettings.AutoPayoutEnabled)
                    {
                        _logger.LogInformation("Automatic payouts are disabled");
                        await Task.Delay(TimeSpan.FromHours(24), stoppingToken);
                        continue;
                    }

                    // Check if payout should run based on frequency
                    if (ShouldRunPayout(commissionSettings.PayoutFrequency, now))
                    {
                        await ProcessPayoutAsync(unitOfWork, emailService, commissionSettings);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // The app is stopping (a deploy or a restart) while the worker waits: not an error, so not in Błędy strony
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while processing automatic payouts");
            }

            // Check once per day at midnight UTC
            var nextRun = DateTime.UtcNow.Date.AddDays(1);
            var delay = nextRun - DateTime.UtcNow;
            _logger.LogInformation("Next payout check scheduled for: {NextRun}", nextRun);
            await Task.Delay(delay, stoppingToken);
        }
    }

    private bool ShouldRunPayout(PayoutFrequency frequency, DateTime now)
    {
        return frequency switch
        {
            PayoutFrequency.Daily => true, // Run every day
            PayoutFrequency.Weekly => now.DayOfWeek == DayOfWeek.Monday, // Every Monday
            PayoutFrequency.BiWeekly => now.DayOfWeek == DayOfWeek.Monday && (now.Day <= 7 || now.Day >= 15), // 1st or 3rd Monday of month
            PayoutFrequency.Monthly => now.Day == 1, // First day of month
            _ => false
        };
    }

    private async Task ProcessPayoutAsync(IUnitOfWork unitOfWork, IEmailService emailService, CommissionSettings settings)
    {
        try
        {
            // Get all pending earnings
            var allEarnings = await unitOfWork.Repository<DeveloperEarnings>().GetAllAsync();
            var pendingEarnings = allEarnings.Where(de => de.PayoutStatus == PayoutStatus.Pending).ToList();

            if (!pendingEarnings.Any())
            {
                _logger.LogInformation("No pending earnings to payout");
                return;
            }

            var totalPending = pendingEarnings.Sum(de => de.DeveloperCommission);

            // Check minimum threshold
            if (totalPending < settings.MinimumPayoutAmount)
            {
                _logger.LogInformation(
                    "Pending amount {Amount} is below minimum threshold {Threshold}, skipping payout",
                    totalPending, settings.MinimumPayoutAmount);
                return;
            }

            _logger.LogInformation(
                "Processing automatic payout of {Amount} for {Count} earnings records",
                totalPending, pendingEarnings.Count);

            // In a real implementation, you would integrate with Stripe Payouts API
            // For now, we'll mark the earnings as processed
            var payoutDate = DateTime.UtcNow;
            var payoutId = $"auto_payout_{payoutDate:yyyyMMddHHmmss}";

            foreach (var earning in pendingEarnings)
            {
                earning.PayoutStatus = PayoutStatus.Processed;
                earning.PayoutDate = payoutDate;
                earning.PayoutId = payoutId;
                unitOfWork.Repository<DeveloperEarnings>().Update(earning);
            }

            await unitOfWork.SaveChangesAsync();

            // Send notification email
            await SendPayoutNotificationAsync(emailService, totalPending, pendingEarnings.Count, payoutId);

            _logger.LogInformation(
                "Automatic payout completed: {Amount} paid out to developer",
                totalPending);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing automatic payout");
            throw;
        }
    }

    // To the developer (IEmailService.SendDeveloperNoticeAsync: Developer:Email, English, the notice layout); money in PLN
    private async Task SendPayoutNotificationAsync(
        IEmailService emailService,
        decimal amount,
        int transactionCount,
        string payoutId)
    {
        using var scope = _serviceProvider.CreateScope();
        var words = scope.ServiceProvider.GetRequiredService<ILocalizationService>();
        string T(string key) => words.GetStringIn(key, System.Globalization.CultureInfo.GetCultureInfo("en-US")) ?? key;
        var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');

        await emailService.SendDeveloperNoticeAsync(string.Format(T("DevMail_PayoutPaidSubject"), EarningsReport.Money(amount)), new NoticeMail
        {
            Language = "en",
            Title = T("DevMail_AutoPayoutTitle"),
            Intro = string.Format(T("DevMail_AutoPayoutIntro"), EarningsReport.Money(amount), transactionCount),
            Items = [new NoticeItem(T("DevMail_PayoutWhat"), null, [string.Format(T("DevMail_PayoutId"), payoutId)])],
            ButtonText = T("DevMail_EarningsButton"),
            ButtonUrl = baseUrl + "/AdminDeveloper/Earnings",
            Reason = T("DevMail_Reason"),
        });
    }
}
