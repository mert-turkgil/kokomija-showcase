using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

/// <summary>A real Turnstile key's answer must name this shop; Cloudflare's test keys always say example.com.</summary>
public class TurnstileHostTests
{
    private const string RealKey = "0x4AAAAAAA";
    private const string Shop = "https://kokomija.com";

    [Theory]
    [InlineData("kokomija.com")]
    [InlineData("www.kokomija.com")]
    [InlineData("KOKOMIJA.COM")]
    public void This_shop_passes(string hostname) =>
        Assert.True(TurnstileService.IsExpectedHost(RealKey, Shop, hostname));

    [Theory]
    [InlineData("evil.example")]
    [InlineData("kokomija.com.evil.example")]
    [InlineData("")]
    [InlineData(null)]
    public void Another_site_fails(string? hostname) =>
        Assert.False(TurnstileService.IsExpectedHost(RealKey, Shop, hostname));

    [Fact]
    public void A_www_base_address_accepts_the_bare_name() =>
        Assert.True(TurnstileService.IsExpectedHost(RealKey, "https://www.kokomija.com", "kokomija.com"));

    [Theory]
    [InlineData("1x0000000000000000000000000000000AA")]
    [InlineData("2x0000000000000000000000000000000AA")]
    [InlineData("3x0000000000000000000000000000000AA")]
    public void Test_keys_skip_the_check(string secret) =>
        Assert.True(TurnstileService.IsExpectedHost(secret, Shop, "example.com"));

    [Fact]
    public void No_base_address_can_not_be_compared() =>
        Assert.True(TurnstileService.IsExpectedHost(RealKey, null, "anything.example"));
}
