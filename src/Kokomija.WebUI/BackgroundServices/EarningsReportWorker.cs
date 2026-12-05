using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.BackgroundServices;

/// <summary>
/// The developer's earnings reports, by e-mail (IEmailService.SendDeveloperNoticeAsync: Developer:Email, English, the shop's
/// notice layout): the day before, the week before (from Monday) and the month before (from the 1st), each from nine in the
/// Polish morning (EarningsReport). A period is reported once: the last one sent is kept in SiteSettings, so a restart, a slow
/// hour or two servers never send it twice, and one missed while the site was down goes at the next check. A period with no
/// paid order sends nothing. The numbers count as the developer page does: commission minus what refunds took back.
/// </summary>
public class EarningsReportWorker : BackgroundService
{
    private const string SettingsCategory = "DeveloperReport";
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(30);

    private readonly ILogger<EarningsReportWorker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;

    public EarningsReportWorker(ILogger<EarningsReportWorker> logger, IServiceProvider serviceProvider, IConfiguration configuration)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _configuration = configuration;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the site start first
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                var email = scope.ServiceProvider.GetRequiredService<IEmailService>();
                var words = scope.ServiceProvider.GetRequiredService<ILocalizationService>();
                string T(string key) => words.GetStringIn(key, CultureInfo.GetCultureInfo("en-US")) ?? key;
                foreach (var cadence in new[] { ReportCadence.Daily, ReportCadence.Weekly, ReportCadence.Monthly })
                    await ReportAsync(cadence, unitOfWork, email, T, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Earnings reports could not be checked");
            }

            try { await Task.Delay(CheckEvery, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task ReportAsync(ReportCadence cadence, IUnitOfWork unitOfWork, IEmailService email, Func<string, string> T, CancellationToken stop)
    {
        var now = DateTime.UtcNow;
        var period = EarningsReport.Previous(cadence, now);
        var key = $"DeveloperReport.{cadence}";
        var ledger = (await unitOfWork.SiteSettings.FindAsync(s => s.Key == key)).FirstOrDefault();
        if (!EarningsReport.Due(period, now, ledger?.Value))
            return;

        var totals = EarningsReport.Totals(await EarningsAsync(unitOfWork, period, stop));
        if (totals.Orders > 0)
        {
            var before = EarningsReport.Totals(await EarningsAsync(unitOfWork, EarningsReport.Before(period), stop));
            var sent = await email.SendDeveloperNoticeAsync(
                string.Format(T("DevReport_Subject"), EarningsReport.Name(period), EarningsReport.Money(totals.Commission)),
                Mail(period, totals, before, T));
            // Not sent (no address, the mail server away): tried again at the next check
            if (!sent) return;
            _logger.LogInformation("{Cadence} earnings report sent for {Period}: {Commission}", cadence, period.Key, totals.Commission);
        }

        if (ledger == null)
            await unitOfWork.SiteSettings.AddAsync(new SiteSetting { Key = key, Value = period.Key, Category = SettingsCategory, Description = "The last earnings report sent" });
        else
            ledger.Value = period.Key;
        await unitOfWork.SaveChangesAsync();
    }

    private static Task<List<DeveloperEarnings>> EarningsAsync(IUnitOfWork unitOfWork, ReportPeriod period, CancellationToken stop) =>
        unitOfWork.Repository<DeveloperEarnings>().Query()
            .AsNoTracking()
            .Where(e => e.EarnedAt >= period.StartUtc && e.EarnedAt < period.EndUtc)
            .ToListAsync(stop);

    private NoticeMail Mail(ReportPeriod period, EarningsTotals totals, EarningsTotals before, Func<string, string> T)
    {
        var lines = new List<string> { string.Format(T("DevReport_Commission"), EarningsReport.Money(totals.Commission)) };
        if (EarningsReport.Change(totals.Commission, before.Commission) is int change)
        {
            var sign = change > 0 ? "+" : change < 0 ? "−" : "±";
            lines.Add(string.Format(T("DevReport_Change"), EarningsReport.Name(EarningsReport.Before(period)), $"{sign}{Math.Abs(change)}%"));
        }
        if (totals.TakenBack > 0)
            lines.Add(string.Format(T("DevReport_TakenBack"), EarningsReport.Money(totals.TakenBack)));
        lines.Add(string.Format(T("DevReport_Waiting"), EarningsReport.Money(totals.Waiting)));
        if (totals.PaidOut > 0)
            lines.Add(string.Format(T("DevReport_PaidOut"), EarningsReport.Money(totals.PaidOut)));

        var baseUrl = (_configuration["AppSettings:BaseUrl"] ?? "https://kokomija.com").TrimEnd('/');
        return new NoticeMail
        {
            Language = "en",
            Title = string.Format(T("DevReport_Title"), EarningsReport.Name(period)),
            Intro = string.Format(T("DevReport_Intro"), totals.Orders, EarningsReport.Money(totals.Sales)),
            Items = [new NoticeItem(T("DevReport_Numbers"), null, lines)],
            ButtonText = T("DevMail_EarningsButton"),
            ButtonUrl = baseUrl + "/AdminDeveloper/Earnings",
            Reason = T("DevReport_Reason"),
        };
    }
}
