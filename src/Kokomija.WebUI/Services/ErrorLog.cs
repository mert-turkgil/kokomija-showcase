using System.Threading.Channels;
using Kokomija.Data.Abstract;
using Kokomija.Entity;

namespace Kokomija.Services
{
    /// <summary>One error as a logger saw it, waiting to be written (ErrorLogWriter).</summary>
    public sealed record ErrorLogEntry(DateTime At, string Level, string Category, string? Template, string Message,
        string? ExceptionType, string? Detail, string? Path);

    /// <summary>The errors waiting to be written: a bounded queue, so a storm of errors never holds the site up.</summary>
    public sealed class ErrorLogQueue
    {
        private readonly Channel<ErrorLogEntry> _channel = Channel.CreateBounded<ErrorLogEntry>(
            new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        public bool Add(ErrorLogEntry entry) => _channel.Writer.TryWrite(entry);

        public ChannelReader<ErrorLogEntry> Reader => _channel.Reader;
    }

    /// <summary>
    /// A logger provider that hands every Error and Critical to the queue: the site's errors in the database, readable by Root without
    /// FTP. Entity Framework's own messages and the writer's are left out, so writing an error can never log another one forever.
    /// </summary>
    public sealed class DbErrorLoggerProvider : ILoggerProvider
    {
        private readonly ErrorLogQueue _queue;
        private readonly IHttpContextAccessor _http;

        public DbErrorLoggerProvider(ErrorLogQueue queue, IHttpContextAccessor http)
        {
            _queue = queue;
            _http = http;
        }

        public static bool Skips(string category) =>
            category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || category == typeof(ErrorLogWriter).FullName;

        public ILogger CreateLogger(string categoryName) => new DbErrorLogger(categoryName, _queue, _http);

        public void Dispose() { }

        private sealed class DbErrorLogger : ILogger
        {
            private readonly string _category;
            private readonly ErrorLogQueue _queue;
            private readonly IHttpContextAccessor _http;

            public DbErrorLogger(string category, ErrorLogQueue queue, IHttpContextAccessor http)
            {
                _category = category;
                _queue = queue;
                _http = http;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error && !Skips(_category);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                try
                {
                    var template = state is IReadOnlyList<KeyValuePair<string, object?>> pairs
                        ? pairs.FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string
                        : null;
                    var path = _http.HttpContext?.Request is { } request ? $"{request.Method} {request.Path}" : null;
                    _queue.Add(new ErrorLogEntry(DateTime.UtcNow, logLevel.ToString(), _category, template, formatter(state, exception),
                        exception?.GetType().FullName, exception?.ToString(), path));
                }
                catch
                {
                    // A logger must never throw
                }
            }
        }
    }

    /// <summary>
    /// Writes the queued errors: the same one counts up on its row (ErrorLogRules.Fingerprint), a solved one opens again when it comes
    /// back, and a new one or one that keeps coming is e-mailed to the developer (ErrorLogRules.ShouldAlert). Once a day it forgets rows
    /// not seen for 90 days.
    /// </summary>
    public sealed class ErrorLogWriter : BackgroundService
    {
        private readonly ErrorLogQueue _queue;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ErrorLogWriter> _logger;
        private DateTime _sweptAt = DateTime.MinValue;

        public ErrorLogWriter(ErrorLogQueue queue, IServiceScopeFactory scopes, ILogger<ErrorLogWriter> logger)
        {
            _queue = queue;
            _scopes = scopes;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var entry in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await WriteAsync(entry);
                }
                catch (Exception ex)
                {
                    // Left out of the queue by its category: this can't feed itself
                    _logger.LogError(ex, "An error could not be written to the error log");
                }
            }
        }

        public async Task WriteAsync(ErrorLogEntry entry)
        {
            using var scope = _scopes.CreateScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var rows = unitOfWork.Repository<AppError>();
            var fingerprint = ErrorLogRules.Fingerprint(entry.Category, entry.Template, entry.Message, entry.ExceptionType);
            var row = await rows.FirstOrDefaultAsync(e => e.Fingerprint == fingerprint);
            var before = row?.Count ?? 0;
            if (row == null)
            {
                row = new AppError { Fingerprint = fingerprint, FirstSeen = entry.At };
                await rows.AddAsync(row);
            }
            row.Level = entry.Level;
            row.Category = Cut(entry.Category, 256)!;
            row.Message = Cut(entry.Message, 2000)!;
            row.ExceptionType = Cut(entry.ExceptionType, 256);
            row.Detail = Cut(entry.Detail, 8000);
            row.Path = Cut(entry.Path, 512) ?? row.Path;
            row.Count = before + 1;
            row.LastSeen = entry.At;
            row.ResolvedAt = null;

            var alert = ErrorLogRules.ShouldAlert(before, row.Count, row.AlertedAt, entry.At);
            if (alert) row.AlertedAt = entry.At;
            await unitOfWork.SaveChangesAsync();

            if (alert)
            {
                var email = scope.ServiceProvider.GetRequiredService<IEmailService>();
                await email.SendDeveloperAlertAsync(
                    before == 0 ? $"New error on the site: {Cut(row.Message, 80)}" : $"An error keeps coming ({row.Count}×): {Cut(row.Message, 80)}",
                    $"{row.Category}\n{row.Message}\n{row.Path}\nSeen {row.Count}× since {row.FirstSeen:yyyy-MM-dd HH:mm} UTC.\nRead it in the panel: Dla dewelopera → Błędy strony.");
            }

            if (entry.At - _sweptAt > TimeSpan.FromDays(1))
            {
                _sweptAt = entry.At;
                var before90 = entry.At - ErrorLogRules.KeepFor;
                rows.RemoveRange(await rows.FindAsync(e => e.LastSeen < before90));
                await unitOfWork.SaveChangesAsync();
            }
        }

        private static string? Cut(string? text, int max) => text == null ? null : text.Length <= max ? text : text[..max];
    }
}
