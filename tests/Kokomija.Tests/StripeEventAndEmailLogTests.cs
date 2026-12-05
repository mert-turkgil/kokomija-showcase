using System.Net.Mail;
using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

public class StripeEventAndEmailLogTests : IDisposable
{
    private readonly ServiceProvider _services;

    public StripeEventAndEmailLogTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        collection.AddScoped<IUnitOfWork>(sp => new UnitOfWork(sp.GetRequiredService<ApplicationDbContext>(), sp.GetRequiredService<UserManager<ApplicationUser>>()));
        _services = collection.BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    private StripeEventLedger Ledger() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<StripeEventLedger>.Instance);

    private EmailLogBook Book() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailLogBook>.Instance);

    private T Read<T>(Func<ApplicationDbContext, T> read)
    {
        using var scope = _services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    [Theory]
    [InlineData(StripeEventStatus.Processed, 0, StripeEventStart.AlreadyDone)]
    [InlineData(StripeEventStatus.Ignored, 0, StripeEventStart.AlreadyDone)]
    [InlineData(StripeEventStatus.Failed, 0, StripeEventStart.Run)]          // Stripe's retry after a failure runs it
    [InlineData(StripeEventStatus.Received, 1, StripeEventStart.InProgress)] // another delivery is running it now
    [InlineData(StripeEventStatus.Received, 6, StripeEventStart.Run)]        // that run was cut short (the app stopped)
    public void An_event_runs_again_only_after_a_failure_or_a_run_that_was_cut_short(StripeEventStatus status, int minutesAgo, StripeEventStart expected)
    {
        var now = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, StripeEventRules.Decide(status, now.AddMinutes(-minutesAgo), now));
    }

    [Fact]
    public async Task One_event_runs_once_however_often_Stripe_delivers_it()
    {
        var ledger = Ledger();

        Assert.Equal(StripeEventStart.Run, await ledger.BeginAsync("evt_1", "checkout.session.completed", "cs_1", false, "hash"));
        Assert.Equal(StripeEventStart.InProgress, await ledger.BeginAsync("evt_1", "checkout.session.completed", "cs_1", false, "hash"));

        await ledger.FinishAsync("evt_1", handled: true);
        Assert.Equal(StripeEventStart.AlreadyDone, await ledger.BeginAsync("evt_1", "checkout.session.completed", "cs_1", false, "hash"));

        var row = Read(db => db.StripeEvents.Single());
        Assert.Equal(StripeEventStatus.Processed, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal("cs_1", row.ObjectId);
        Assert.NotNull(row.ProcessedAt);
    }

    [Fact]
    public async Task A_failed_event_keeps_its_reason_and_runs_again_on_the_next_delivery()
    {
        var ledger = Ledger();
        await ledger.BeginAsync("evt_2", "charge.refunded", "ch_1", false, "hash");
        await ledger.FailAsync("evt_2", "The database was away\n   at Kokomija.Something()");

        var failed = Read(db => db.StripeEvents.Single());
        Assert.Equal(StripeEventStatus.Failed, failed.Status);
        Assert.DoesNotContain("\n", failed.LastError);   // one line, readable in a table

        Assert.Equal(StripeEventStart.Run, await ledger.BeginAsync("evt_2", "charge.refunded", "ch_1", false, "hash"));
        await ledger.FinishAsync("evt_2", handled: true);

        var done = Read(db => db.StripeEvents.Single());
        Assert.Equal(StripeEventStatus.Processed, done.Status);
        Assert.Equal(2, done.Attempts);
        Assert.Null(done.LastError);
    }

    [Fact]
    public async Task An_event_the_shop_does_nothing_with_is_recorded_as_ignored()
    {
        var ledger = Ledger();
        await ledger.BeginAsync("evt_3", "customer.created", "cus_1", true, "hash");
        await ledger.FinishAsync("evt_3", handled: false);

        Assert.Equal(StripeEventStatus.Ignored, Read(db => db.StripeEvents.Single()).Status);
        Assert.Equal(StripeEventStart.AlreadyDone, await ledger.BeginAsync("evt_3", "customer.created", "cus_1", true, "hash"));
    }

    [Fact]
    public void The_payload_is_kept_only_as_a_hash()
    {
        var hash = StripeEventRules.Hash("{\"id\":\"evt_1\"}");
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, StripeEventRules.Hash("{\"id\":\"evt_1\"}"));
        Assert.NotEqual(hash, StripeEventRules.Hash("{\"id\":\"evt_2\"}"));
    }

    [Theory]
    [InlineData(EmailKinds.PasswordReset, true)]
    [InlineData(EmailKinds.EmailVerification, true)]
    [InlineData(EmailKinds.StaffSignInCode, true)]
    [InlineData(EmailKinds.Support, true)]       // a guest's secret link to their messages
    [InlineData(EmailKinds.OrderConfirmation, false)]
    [InlineData(null, false)]
    public void A_message_that_carries_access_is_never_kept(string? kind, bool sensitive)
    {
        Assert.Equal(sensitive, EmailKinds.IsSensitive(kind));
    }

    [Fact]
    public async Task A_sent_e_mail_keeps_no_copy_a_failed_one_keeps_it_for_sending_again()
    {
        var book = Book();
        var sent = await book.StartAsync(new EmailLog { Recipient = "anna@example.com", Subject = "Zamówienie", Kind = EmailKinds.OrderConfirmation });
        await book.SentAsync(sent);
        var failed = await book.StartAsync(new EmailLog { Recipient = "jan@example.com", Subject = "Zamówienie", Kind = EmailKinds.OrderConfirmation });
        await book.FailedAsync(failed, "SMTP 535 · Authentication failed", "<p>Dziękujemy</p>");

        var rows = Read(db => db.EmailLogs.OrderBy(e => e.Id).ToList());
        Assert.Equal(EmailLogStatus.Sent, rows[0].Status);
        Assert.Null(rows[0].Body);
        Assert.NotNull(rows[0].SentAt);
        Assert.Equal(EmailLogStatus.Failed, rows[1].Status);
        Assert.Equal("<p>Dziękujemy</p>", rows[1].Body);
        Assert.Equal("SMTP 535 · Authentication failed", rows[1].Error);

        Assert.NotNull(await book.ResendableAsync(rows[1].Id));
        await book.MarkResentAsync(rows[1].Id);
        Assert.Null(await book.ResendableAsync(rows[1].Id));       // once only
        Assert.Null(Read(db => db.EmailLogs.Single(e => e.Id == rows[1].Id)).Body);
    }

    [Fact]
    public async Task A_failed_password_link_is_logged_without_its_copy_and_cant_be_sent_again()
    {
        var book = Book();
        var id = await book.StartAsync(new EmailLog { Recipient = "anna@example.com", Subject = "Resetowanie hasła", Kind = EmailKinds.PasswordReset });
        await book.FailedAsync(id, "SMTP 554", "<a href=\"https://kokomija.com/reset?token=secret\">Reset</a>");

        var row = Read(db => db.EmailLogs.Single());
        Assert.True(row.Sensitive);
        Assert.Null(row.Body);
        Assert.Null(await book.ResendableAsync(row.Id));
    }

    [Fact]
    public void The_mail_servers_own_words_are_kept_on_one_line()
    {
        var error = new SmtpException("Mailbox unavailable", new InvalidOperationException("550 5.1.1 no such user"))
        {
            StatusCode = SmtpStatusCode.MailboxUnavailable
        };

        var text = EmailKinds.Describe(error);
        Assert.Contains("SMTP 550", text);
        Assert.Contains("no such user", text);
    }
}
