using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class NipRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    private static (DateTime, string?) Try(double minutesAgo, string? code) => (Now.AddMinutes(-minutesAgo), code);

    [Fact]
    public void A_first_try_is_allowed() => Assert.True(NipAttempts.Check(Array.Empty<(DateTime, string?)>(), Now).CanAttempt);

    [Theory]
    [InlineData("TIMEOUT")]
    [InlineData("ERROR")]
    [InlineData("BUSY")]
    [InlineData("InternalServerError")]
    [InlineData("STAFF_OK")]
    [InlineData("STAFF_NOT_FOUND")]
    [InlineData(null)]
    public void A_register_that_was_down_and_a_staff_check_cost_the_customer_nothing(string? code)
    {
        var tries = Enumerable.Range(0, 20).Select(i => Try(i * 0.1, code));
        Assert.True(NipAttempts.Check(tries, Now).CanAttempt);
    }

    [Fact]
    public void A_wrong_name_can_be_corrected_after_a_short_pause()
    {
        var wait = NipAttempts.Check(new[] { Try(0.1, "NAME_MISMATCH") }, Now);
        Assert.False(wait.CanAttempt);
        Assert.True(wait.WaitTime <= NipAttempts.Pause);

        Assert.True(NipAttempts.Check(new[] { Try(1, "NAME_MISMATCH") }, Now).CanAttempt);
    }

    [Fact]
    public void Five_answered_tries_in_a_day_is_the_limit_and_the_wait_ends_when_the_oldest_is_a_day_old()
    {
        var tries = new[] { Try(600, "NOT_FOUND"), Try(500, "NAME_MISMATCH"), Try(400, "NOT_FOUND"), Try(300, "TAKEN"), Try(200, "NOT_ACTIVE") };
        var (can, wait) = NipAttempts.Check(tries, Now);
        Assert.False(can);
        Assert.Equal(TimeSpan.FromMinutes(24 * 60 - 600), wait);
    }

    [Fact]
    public void Tries_older_than_a_day_no_longer_count()
    {
        var tries = new[] { Try(1500, "NOT_FOUND"), Try(1490, "NOT_FOUND"), Try(1480, "NOT_FOUND"), Try(1470, "NOT_FOUND"), Try(1460, "NOT_FOUND"), Try(5, "NOT_FOUND") };
        Assert.True(NipAttempts.Check(tries, Now).CanAttempt);
    }

    [Theory]
    [InlineData("Czynny", true)]
    [InlineData("czynny", true)]
    [InlineData(" Zwolniony ", true)]
    [InlineData("Niezarejestrowany", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_an_active_or_exempt_vat_payer_is_verified(string? status, bool active) => Assert.Equal(active, NipRegister.IsActive(status));
}
