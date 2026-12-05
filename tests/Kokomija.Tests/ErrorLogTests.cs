using System.Reflection;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>The site's own error log: one row per kind of error, the developer told about new ones (ErrorLogRules, ErrorLogWriter).</summary>
public sealed class ErrorLogTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private readonly ServiceProvider _services;

    public class Alerts : DispatchProxy
    {
        public List<string> Sent { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IEmailService.SendDeveloperAlertAsync)) throw new NotSupportedException(method.Name);
            Sent.Add((string)args![0]!);
            return Task.CompletedTask;
        }
    }

    private readonly IEmailService _email = DispatchProxy.Create<IEmailService, Alerts>();
    private List<string> Sent => ((Alerts)(object)_email).Sent;

    public ErrorLogTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        collection.AddScoped<IUnitOfWork, UnitOfWork>();
        collection.AddSingleton(_email);
        _services = collection.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    private ErrorLogWriter Writer() =>
        new(new ErrorLogQueue(), _services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ErrorLogWriter>.Instance);

    private static ErrorLogEntry Entry(string message, DateTime at, string? template = null) =>
        new(at, "Error", "Kokomija.Services.OrderService", template, message, "System.InvalidOperationException", "stack", "POST /Checkout");

    private List<AppError> Rows()
    {
        using var scope = _services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AppErrors.AsNoTracking().ToList();
    }

    [Fact]
    public void The_same_error_with_other_numbers_is_one_kind()
    {
        var a = ErrorLogRules.Fingerprint("C", null, "Order 12 failed for 3f2504e0-4f89-11d3-9a0c-0305e82c3301", "X");
        var b = ErrorLogRules.Fingerprint("C", null, "Order 13 failed for 8c9e8a1d-0000-4bbb-8ccc-111122223333", "X");
        Assert.Equal(a, b);
        Assert.NotEqual(a, ErrorLogRules.Fingerprint("D", null, "Order 12 failed", "X"));
        Assert.Equal(ErrorLogRules.Fingerprint("C", "Order {Id} failed", "Order 1 failed", "X"),
            ErrorLogRules.Fingerprint("C", "Order {Id} failed", "Order 2 failed", "X"));
    }

    [Theory]
    [InlineData(0, 1, null, true)]        // new
    [InlineData(1, 2, null, false)]       // again, under the first threshold
    [InlineData(9, 10, 24, true)]         // passes 10, the last e-mail a day ago
    [InlineData(9, 10, 1, false)]         // passes 10, but an e-mail went an hour ago
    [InlineData(10, 11, 24, false)]
    public void New_errors_and_ones_that_keep_coming_are_emailed(int before, int after, int? hoursSinceAlert, bool expected) =>
        Assert.Equal(expected, ErrorLogRules.ShouldAlert(before, after, hoursSinceAlert is int h ? Now.AddHours(-h) : null, Now));

    [Fact]
    public async Task One_row_counts_up_and_a_solved_one_opens_again()
    {
        var writer = Writer();
        await writer.WriteAsync(Entry("Order 1 failed", Now));
        await writer.WriteAsync(Entry("Order 2 failed", Now.AddMinutes(1)));

        var row = Assert.Single(Rows());
        Assert.Equal(2, row.Count);
        Assert.Equal("POST /Checkout", row.Path);
        Assert.Single(Sent);   // only the new one

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AppErrors.Single().ResolvedAt = Now.AddMinutes(2);
            db.SaveChanges();
        }
        await writer.WriteAsync(Entry("Order 3 failed", Now.AddMinutes(3)));
        Assert.Null(Assert.Single(Rows()).ResolvedAt);
    }

    [Fact]
    public void Entity_frameworks_own_messages_and_the_writers_stay_out()
    {
        var queue = new ErrorLogQueue();
        var provider = new DbErrorLoggerProvider(queue, new HttpContextAccessor());
        provider.CreateLogger("Microsoft.EntityFrameworkCore.Update").LogError("db failed");
        provider.CreateLogger(typeof(ErrorLogWriter).FullName!).LogError("could not write");
        provider.CreateLogger("Kokomija.Services.X").LogWarning("only a warning");
        provider.CreateLogger("Kokomija.Services.X").LogError("Order {Id} failed", 7);

        Assert.True(queue.Reader.TryRead(out var entry));
        Assert.Equal(("Kokomija.Services.X", "Order {Id} failed", "Order 7 failed"), (entry!.Category, entry.Template, entry.Message));
        Assert.False(queue.Reader.TryRead(out _));
    }
}
