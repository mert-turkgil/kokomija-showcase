using Kokomija.Services;

namespace Kokomija.Tests;

/// <summary>Language, theme and cookies follow the shopper between devices: who wins when the account and the device meet.</summary>
public class DeviceChoiceTests
{
    private static readonly DateTime Now = new(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc);

    private static CookieChoice Choice(bool analytics = false, string version = CookieChoice.CurrentVersion, int daysAgo = 1) =>
        new(analytics, false, version, Now.AddDays(-daysAgo));

    [Fact]
    public void The_account_reaches_a_new_device()
    {
        Assert.Equal(("en-US", (string?)null), DeviceChoice.Reconcile("en-US", null));
    }

    [Fact]
    public void The_account_wins_over_a_different_device()
    {
        Assert.Equal(("dark", (string?)null), DeviceChoice.Reconcile("dark", "light"));
    }

    [Fact]
    public void A_guests_choice_fills_an_empty_account()
    {
        Assert.Equal(((string?)null, "en-US"), DeviceChoice.Reconcile(null, "en-US"));
    }

    [Theory]
    [InlineData("dark", "dark")]
    [InlineData(null, null)]
    [InlineData("", "")]
    public void Nothing_to_do_changes_nothing(string? account, string? device)
    {
        Assert.Equal(((string?)null, (string?)null), DeviceChoice.Reconcile(account, device));
    }

    [Fact]
    public void A_current_cookie_choice_reaches_a_new_device()
    {
        var onAccount = Choice(analytics: true);

        var (toDevice, toAccount) = CookieChoice.Reconcile(onAccount, null, Now);

        Assert.Equal(onAccount, toDevice);
        Assert.Null(toAccount);
    }

    [Fact]
    public void A_guests_cookie_choice_fills_the_account()
    {
        var onDevice = Choice();

        var (toDevice, toAccount) = CookieChoice.Reconcile(null, onDevice, Now);

        Assert.Null(toDevice);
        Assert.Equal(onDevice, toAccount);
    }

    [Fact]
    public void After_a_year_the_visitor_is_asked_again()
    {
        var old = Choice(daysAgo: 366);

        Assert.False(old.IsCurrent(Now));
        Assert.Equal(((CookieChoice?)null, (CookieChoice?)null), CookieChoice.Reconcile(old, old, Now));
    }

    [Fact]
    public void New_wording_asks_again()
    {
        Assert.False(Choice(version: "1").IsCurrent(Now));
    }

    [Fact]
    public void An_old_account_choice_gives_way_to_a_current_device()
    {
        var device = Choice();

        var (toDevice, toAccount) = CookieChoice.Reconcile(Choice(daysAgo: 400), device, Now);

        Assert.Null(toDevice);
        Assert.Equal(device, toAccount);
    }
}
