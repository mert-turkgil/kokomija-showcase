using Kokomija.Data;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kokomija.Tests
{
    public class SystemReportTests : IDisposable
    {
        private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;
        private readonly SystemReportLedger _ledger;

        public SystemReportTests()
        {
            var collection = new ServiceCollection();
            collection.AddLogging();
            var dbName = Guid.NewGuid().ToString();
            collection.AddDbContext<ApplicationDbContext>(o => o
                .UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
            collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
            _services = collection.BuildServiceProvider();
            _scope = _services.CreateScope();
            var db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            _ledger = new SystemReportLedger(new UnitOfWork(db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()));
        }

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }

        private static SystemReportState State(DateTime? sent, DateTime? tried = null, string? error = null) =>
            new(sent, tried ?? sent, error, CleanupTally.None);

        [Fact]
        public void The_first_report_goes_out_at_once()
        {
            Assert.True(SystemReportSchedule.IsDue(State(null), Now, 90));
        }

        [Fact]
        public void The_next_one_waits_three_months()
        {
            Assert.False(SystemReportSchedule.IsDue(State(Now.AddDays(-89)), Now, 90));
            Assert.True(SystemReportSchedule.IsDue(State(Now.AddDays(-90)), Now, 90));
        }

        [Fact]
        public void A_failed_send_is_tried_again_after_a_day_not_on_every_check()
        {
            var failed = State(Now.AddDays(-120), Now.AddHours(-12), "SMTP down");
            Assert.False(SystemReportSchedule.IsDue(failed, Now, 90));
            Assert.True(SystemReportSchedule.IsDue(failed with { TriedAt = Now.AddHours(-25) }, Now, 90));

            var neverSent = State(null, Now.AddHours(-1), "SMTP down");
            Assert.False(SystemReportSchedule.IsDue(neverSent, Now, 90));
        }

        [Fact]
        public async Task A_restart_remembers_the_last_report_so_a_deploy_sends_nothing()
        {
            await _ledger.MarkSentAsync(Now.AddDays(-3));
            var state = await _ledger.ReadAsync();
            Assert.Equal(Now.AddDays(-3), state.SentAt);
            Assert.False(SystemReportSchedule.IsDue(state, Now, 90));
        }

        [Fact]
        public async Task Cleanup_runs_add_up_until_a_report_goes_out()
        {
            await _ledger.AddCleanupAsync(2, 5, 10, Array.Empty<string>());
            await _ledger.AddCleanupAsync(0, 1, 3, new[] { "clearing temporary files: access denied" });

            var state = await _ledger.ReadAsync();
            Assert.Equal(new[] { 2, 6, 13, 2 }, new[] { state.Cleanup.Moved, state.Cleanup.Deleted, state.Cleanup.Temp, state.Cleanup.Runs });
            Assert.Equal(new[] { "clearing temporary files: access denied" }, state.Cleanup.Problems);

            await _ledger.MarkSentAsync(Now);
            state = await _ledger.ReadAsync();
            Assert.Equal(0, state.Cleanup.Deleted + state.Cleanup.Temp + state.Cleanup.Moved + state.Cleanup.Runs);
            Assert.Empty(state.Cleanup.Problems);
        }

        [Fact]
        public async Task A_failed_send_keeps_the_tally_and_the_reason()
        {
            await _ledger.AddCleanupAsync(0, 4, 0, Array.Empty<string>());
            await _ledger.MarkFailedAsync(Now, "Mailbox unavailable");

            var state = await _ledger.ReadAsync();
            Assert.Null(state.SentAt);
            Assert.Equal(Now, state.TriedAt);
            Assert.Equal("Mailbox unavailable", state.LastError);
            Assert.Equal(4, state.Cleanup.Deleted);
        }

        [Fact]
        public async Task Only_the_last_ten_problems_are_kept()
        {
            for (var i = 1; i <= 12; i++)
                await _ledger.AddCleanupAsync(0, 0, 0, new[] { $"problem {i}\nsecond line" });

            var problems = (await _ledger.ReadAsync()).Cleanup.Problems;
            Assert.Equal(10, problems.Count);
            Assert.Equal("problem 3 second line", problems[0]);
            Assert.Equal("problem 12 second line", problems[^1]);
        }
    }
}
