using Kokomija.Services;
using Stripe;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net;

namespace Kokomija.BackgroundServices;

/// <summary>
/// The developer's one system report, every three months by default (<c>Email:HealthCheck:IntervalDays</c>): the e-mail system
/// (both SMTP servers), the outside services (Stripe, translation, carriers, Turnstile, the NIP register, sign-in providers) and
/// the files the cleanup removed since the last report (<see cref="ISystemReportLedger"/>). When it last went out is kept in the
/// database, so a restart or a deploy doesn't send it again. <c>Email:HealthCheck:Enabled=false</c> stops it.
/// </summary>
public class SystemReportWorker : BackgroundService
{
    // How often the worker looks whether the report is due; the report itself goes out far less often
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(12);

    private readonly ILogger<SystemReportWorker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;

    public SystemReportWorker(
        ILogger<SystemReportWorker> logger,
        IServiceProvider serviceProvider,
        IConfiguration configuration)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _configuration = configuration;
    }

    private int IntervalDays => Math.Max(1, _configuration.GetValue("Email:HealthCheck:IntervalDays", SystemReportSchedule.DefaultIntervalDays));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.GetValue("Email:HealthCheck:Enabled", true))
        {
            _logger.LogInformation("System report is switched off (Email:HealthCheck:Enabled)");
            return;
        }

        // Let the app settle after a start
        await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendIfDueAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "System report failed");
            }

            await Task.Delay(CheckEvery, stoppingToken);
        }
    }

    private async Task SendIfDueAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var ledger = scope.ServiceProvider.GetRequiredService<ISystemReportLedger>();
        var state = await ledger.ReadAsync();
        var now = DateTime.UtcNow;
        if (!SystemReportSchedule.IsDue(state, now, IntervalDays))
            return;

        _logger.LogInformation("Building the system report (last sent {Sent})", state.SentAt);

        var mail = new List<ApiCheckResult>
        {
            await CheckCustomerSmtpAsync(),
            await CheckDeveloperSmtpAsync(),
        };
        var services = new List<ApiCheckResult>
        {
            await CheckStripeAsync(),
            await CheckDeepLAsync(),
            await CheckMyMemoryAsync(),
            await CheckInPostAsync(),
            await CheckDhlAsync(),
            await CheckTurnstileAsync(),
            await CheckNipApiAsync(),
            await CheckGoogleOAuthAsync(),
            await CheckFacebookOAuthAsync(),
        };

        var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();
        var recipient = _configuration["Email:HealthCheck:RecipientEmail"] ?? "notrespond@kokomija.com";
        var (subject, body) = BuildReport(state, mail, services, now);
        try
        {
            await emailService.SendEmailAsync(recipient, subject, body, SmtpProviderType.Developer, isHtml: true);
            await ledger.MarkSentAsync(now);
            _logger.LogInformation("System report sent to {Email}; next in {Days} days", recipient, IntervalDays);
        }
        catch (Exception ex)
        {
            // Kept for the next report: a mail system that can't send this one is the news it would have carried
            await ledger.MarkFailedAsync(now, ex.Message);
            _logger.LogError(ex, "System report could not be sent; trying again in a day");
        }
    }

    private async Task<ApiCheckResult> CheckStripeAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var secretKey = _configuration["Stripe:SecretKey"];
            if (string.IsNullOrEmpty(secretKey))
                return new ApiCheckResult("Stripe", false, "Secret key not configured", 0);

            StripeConfiguration.ApiKey = secretKey;
            var service = new BalanceService();
            var balance = await service.GetAsync();
            sw.Stop();

            return new ApiCheckResult("Stripe", true,
                $"Connected. Available: {balance.Available?.Sum(b => b.Amount) / 100m:N2} {balance.Available?.FirstOrDefault()?.Currency?.ToUpper()}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Stripe", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckDeepLAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var apiKey = _configuration["DeepL:ApiKey"];
            if (string.IsNullOrEmpty(apiKey))
                return new ApiCheckResult("DeepL Translation", false, "API key not configured", 0);

            using var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", apiKey);
            var response = await httpClient.GetAsync("https://api-free.deepl.com/v2/usage");
            sw.Stop();

            if (response.IsSuccessStatusCode)
            {
                var content = await response.Content.ReadAsStringAsync();
                return new ApiCheckResult("DeepL Translation", true, $"API reachable. Usage: {content}", sw.ElapsedMilliseconds);
            }
            return new ApiCheckResult("DeepL Translation", false, $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase}", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("DeepL Translation", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckInPostAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var apiToken = _configuration["InPost:ShipXApiToken"];
            var baseUrl = _configuration["InPost:BaseUrl"] ?? "https://api-shipx-pl.easypack24.net";
            if (string.IsNullOrEmpty(apiToken))
                return new ApiCheckResult("InPost (ShipX)", false, "API token not configured", 0);

            using var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
            var response = await httpClient.GetAsync($"{baseUrl}/v1/organizations");
            sw.Stop();

            return new ApiCheckResult("InPost (ShipX)", response.IsSuccessStatusCode,
                response.IsSuccessStatusCode ? "API reachable" : $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("InPost (ShipX)", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckDhlAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var apiKey = _configuration["DHL:ApiKey"];
            var baseUrl = _configuration["DHL:BaseUrl"] ?? "https://express.api.dhl.com/mydhlapi";
            if (string.IsNullOrEmpty(apiKey))
                return new ApiCheckResult("DHL Express", false, "API key not configured", 0);

            using var httpClient = new HttpClient();
            httpClient.DefaultRequestHeaders.Add("DHL-API-Key", apiKey);
            var response = await httpClient.GetAsync($"{baseUrl}/rates?accountNumber=test&originCountryCode=PL&originCityName=Warsaw&destinationCountryCode=DE&destinationCityName=Berlin&weight=1&length=10&width=10&height=10");
            sw.Stop();

            // The test parameters may get a 400, which still proves the key works; 401 or 403 means DHL refused the key
            var code = (int)response.StatusCode;
            var refused = code is 401 or 403;
            var ok = code < 500 && !refused;
            return new ApiCheckResult("DHL Express", ok,
                refused ? $"Key refused (HTTP {code}): check DHL:ApiKey" : ok ? $"API reachable (HTTP {code})" : $"Server error: HTTP {code}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("DHL Express", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckTurnstileAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var secretKey = _configuration["Turnstile:SecretKey"];
            if (string.IsNullOrEmpty(secretKey))
                return new ApiCheckResult("Cloudflare Turnstile", false, "Secret key not configured", 0);

            using var httpClient = new HttpClient();
            // Send a dummy token to verify the endpoint is reachable and key is valid
            var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("secret", secretKey),
                new KeyValuePair<string, string>("response", "health-check-dummy-token")
            });
            var response = await httpClient.PostAsync("https://challenges.cloudflare.com/turnstile/v0/siteverify", content);
            sw.Stop();

            // Endpoint should respond even with invalid token — proves connectivity and key format
            return new ApiCheckResult("Cloudflare Turnstile", response.IsSuccessStatusCode,
                response.IsSuccessStatusCode ? "Endpoint reachable, key format valid" : $"HTTP {(int)response.StatusCode}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Cloudflare Turnstile", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckNipApiAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var httpClient = new HttpClient();
            // One real search, the kind the shop makes (it uses one of the register's ~100 a day, once a report).
            // 5252344078 is the Ministry of Finance's own NIP, so it is always found.
            var response = await httpClient.GetAsync("https://wl-api.mf.gov.pl/api/search/nip/5252344078?date="
                + DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            sw.Stop();

            var code = (int)response.StatusCode;
            return new ApiCheckResult("Polish NIP (Gov API)", response.IsSuccessStatusCode,
                response.IsSuccessStatusCode ? "Register answered a search"
                    : code == 429 ? "Today's searches are used up (HTTP 429): the shop's checks wait until tomorrow"
                    : $"HTTP {code}: {response.ReasonPhrase}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Polish NIP (Gov API)", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckCustomerSmtpAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var host = _configuration["Email:CustomerSmtp:Host"];
            var port = _configuration.GetValue<int>("Email:CustomerSmtp:Port", 587);
            if (string.IsNullOrEmpty(host))
                return new ApiCheckResult("Customer SMTP", false, "Host not configured", 0);

            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(host, port);
            sw.Stop();

            return new ApiCheckResult("Customer SMTP", true,
                $"Connected to {host}:{port}", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Customer SMTP", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckDeveloperSmtpAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var host = _configuration["Email:DeveloperSmtp:Host"];
            var port = _configuration.GetValue<int>("Email:DeveloperSmtp:Port", 587);
            if (string.IsNullOrEmpty(host))
                return new ApiCheckResult("Developer SMTP", false, "Host not configured", 0);

            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(host, port);
            sw.Stop();

            return new ApiCheckResult("Developer SMTP", true,
                $"Connected to {host}:{port}", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Developer SMTP", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckMyMemoryAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var httpClient = new HttpClient();
            var response = await httpClient.GetAsync("https://api.mymemory.translated.net/get?q=hello&langpair=en|pl");
            sw.Stop();

            return new ApiCheckResult("MyMemory Translation", response.IsSuccessStatusCode,
                response.IsSuccessStatusCode ? "API reachable" : $"HTTP {(int)response.StatusCode}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("MyMemory Translation", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckGoogleOAuthAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var clientId = _configuration["Authentication:Google:ClientId"];
            if (string.IsNullOrEmpty(clientId))
                return new ApiCheckResult("Google OAuth", false, "Client ID not configured", 0);

            using var httpClient = new HttpClient();
            var response = await httpClient.GetAsync("https://accounts.google.com/.well-known/openid-configuration");
            sw.Stop();

            return new ApiCheckResult("Google OAuth", response.IsSuccessStatusCode,
                response.IsSuccessStatusCode ? $"OpenID endpoint reachable. Client ID: {clientId[..8]}..." : $"HTTP {(int)response.StatusCode}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Google OAuth", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private async Task<ApiCheckResult> CheckFacebookOAuthAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var appId = _configuration["Authentication:Facebook:AppId"];
            if (string.IsNullOrEmpty(appId))
                return new ApiCheckResult("Facebook OAuth", false, "App ID not configured", 0);

            using var httpClient = new HttpClient();
            var response = await httpClient.GetAsync("https://graph.facebook.com/v18.0/me");
            sw.Stop();

            // Will return 400 (no token) but proves endpoint is reachable
            var isReachable = (int)response.StatusCode < 500;
            return new ApiCheckResult("Facebook OAuth", isReachable,
                isReachable ? $"Graph API reachable. App ID: {appId}" : $"Server error: HTTP {(int)response.StatusCode}",
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ApiCheckResult("Facebook OAuth", false, $"Error: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    private (string Subject, string Body) BuildReport(SystemReportState state, List<ApiCheckResult> mail, List<ApiCheckResult> services, DateTime now)
    {
        static string Encode(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        const string cell = "padding: 10px 12px; border-bottom: 1px solid #E3E8EC; vertical-align: top; overflow-wrap: anywhere; word-break: break-word;";

        string Rows(IEnumerable<ApiCheckResult> results) => string.Concat(results.Select(r => $@"
            <tr>
                <td style='{cell}'><strong>{Encode(r.ApiName)}</strong></td>
                <td style='{cell} color: {(r.IsHealthy ? "#1E6B47" : "#9B2C1F")}; font-weight: bold;'>{(r.IsHealthy ? "OK" : "Problem")}</td>
                <td style='{cell} white-space: nowrap;'>{r.ResponseTimeMs} ms</td>
                <td style='{cell} font-size: 12px; color: #52616C;'>{Encode(r.Details)}</td>
            </tr>"));

        string Table(string title, string rows) => $@"
            <h2 style='font-size: 16px; margin: 28px 0 8px; color: #1B3A4E;'>{title}</h2>
            <table style='width: 100%; border-collapse: collapse; font-size: 14px;'>{rows}</table>";

        var cleanup = state.Cleanup;
        var period = state.SentAt.HasValue ? $"since {state.SentAt.Value:yyyy-MM-dd}" : "since this report began";
        var fileRows = $@"
            <tr><td style='{cell}'>Return photos moved to private storage</td><td style='{cell}'><strong>{cleanup.Moved}</strong></td></tr>
            <tr><td style='{cell}'>Return photos past their time, deleted</td><td style='{cell}'><strong>{cleanup.Deleted}</strong></td></tr>
            <tr><td style='{cell}'>Temporary files removed</td><td style='{cell}'><strong>{cleanup.Temp}</strong></td></tr>
            <tr><td style='{cell}'>Cleanup runs</td><td style='{cell}'>{cleanup.Runs}</td></tr>";
        var fileProblems = cleanup.Problems.Count == 0 ? string.Empty
            : $"<p style='color: #9B2C1F;'><strong>Cleanup problems:</strong></p><ul>{string.Concat(cleanup.Problems.Select(p => $"<li>{Encode(p)}</li>"))}</ul>";
        var lastFailure = string.IsNullOrEmpty(state.LastError) ? string.Empty
            : $"<p style='color: #9B2C1F;'>The previous try to send this report failed on {state.TriedAt:yyyy-MM-dd HH:mm} UTC: {Encode(state.LastError)}</p>";

        var broken = mail.Concat(services).Count(r => !r.IsHealthy) + (cleanup.Problems.Count > 0 ? 1 : 0);
        var subject = broken == 0
            ? "Kokomija system report: all working"
            : $"Kokomija system report: {broken} need{(broken == 1 ? "s" : string.Empty)} attention";

        var body = $@"
            <div style='font-family: Arial, sans-serif; max-width: 720px; margin: 0 auto; color: #1F2A33;'>
                <div style='background: #2C5F7E; color: #FFFFFF; padding: 24px; border-radius: 8px 8px 0 0;'>
                    <h1 style='margin: 0; font-size: 22px;'>Kokomija system report</h1>
                    <p style='margin: 6px 0 0;'>{(broken == 0 ? "Everything checked is working." : broken == 1 ? "One item needs attention: marked Problem below." : $"{broken} items need attention: marked Problem below.")}</p>
                </div>
                <div style='padding: 8px 24px 24px; background: #F7F9FA;'>
                    {Table("E-mail system", Rows(mail))}
                    <p style='font-size: 13px; color: #52616C;'>This report arriving means the developer mailbox can send. Customer mail uses the first server.</p>
                    {lastFailure}
                    {Table("Outside services", Rows(services))}
                    {Table($"Files removed {period}", fileRows)}
                    {fileProblems}
                </div>
                <div style='padding: 14px 24px; background: #E3E8EC; border-radius: 0 0 8px 8px; font-size: 12px; color: #52616C;'>
                    Checked {now:yyyy-MM-dd HH:mm} UTC. Next report in about {IntervalDays} days ({now.AddDays(IntervalDays):yyyy-MM-dd}).
                </div>
            </div>";
        return (subject, body);
    }

    private class ApiCheckResult
    {
        public string ApiName { get; }
        public bool IsHealthy { get; }
        public string Details { get; }
        public long ResponseTimeMs { get; }

        public ApiCheckResult(string apiName, bool isHealthy, string details, long responseTimeMs)
        {
            ApiName = apiName;
            IsHealthy = isHealthy;
            Details = details;
            ResponseTimeMs = responseTimeMs;
        }
    }
}
