using System.Collections.Concurrent;
using System.Reflection;
using Kokomija.BackgroundServices;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// The payout worker. A deploy or a restart stops the app while the worker waits; that used to be logged as an error, so Błędy
/// strony recorded (and e-mailed) one after every deploy.
/// </summary>
public sealed class AutomaticPayoutWorkerTests
{
    private sealed class Quick(ILogger<AutomaticPayoutWorker> logger, IServiceProvider services)
        : AutomaticPayoutWorker(logger, services, new ConfigurationBuilder().Build())
    {
        protected override TimeSpan FirstWait => TimeSpan.Zero;
    }

    private sealed class JustStarted(ILogger<AutomaticPayoutWorker> logger, IServiceProvider services)
        : AutomaticPayoutWorker(logger, services, new ConfigurationBuilder().Build())
    {
        protected override TimeSpan FirstWait => TimeSpan.FromHours(1);
    }

    private sealed class Recorded : ILogger<AutomaticPayoutWorker>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception) + (exception == null ? "" : " / " + exception.GetType().Name + ": " + exception.Message)));
        public bool Has(string text) => Entries.Any(e => e.Message.Contains(text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_the_app_right_after_it_started_is_not_an_error()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var log = new Recorded();
        var worker = new JustStarted(log, services);

        // A deploy within five minutes of the last one: the worker is still in its first wait
        await worker.StartAsync(CancellationToken.None);
        for (var i = 0; i < 250 && !log.Has("Automatic Payout Worker started"); i++) await Task.Delay(20);
        await worker.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
        Assert.True(log.Has("Automatic Payout Worker stopped"));
    }

    [Fact]
    public async Task Stopping_the_app_while_payouts_are_off_is_not_an_error()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        collection.AddScoped<IUnitOfWork, UnitOfWork>();
        collection.AddScoped<IEmailService>(_ => DispatchProxy.Create<IEmailService, WardrobeTests.FakeEmail>());
        await using var services = collection.BuildServiceProvider();
        var log = new Recorded();
        var worker = new Quick(log, services);

        // No commission settings: payouts are off, so the worker settles into its day-long wait
        await worker.StartAsync(CancellationToken.None);
        for (var i = 0; i < 250 && !log.Has("Automatic payouts are disabled"); i++) await Task.Delay(20);
        Assert.True(log.Has("Automatic payouts are disabled"), string.Join(" | ", log.Entries.Select(e => $"{e.Level}: {e.Message}")));

        // What a deploy does to it
        await worker.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
        Assert.True(log.Has("Automatic Payout Worker stopped"));
    }
}
