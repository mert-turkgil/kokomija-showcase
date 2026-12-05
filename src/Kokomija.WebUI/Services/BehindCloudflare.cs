using Microsoft.AspNetCore.HttpOverrides;

namespace Kokomija.Services;

/// <summary>
/// The site is behind Cloudflare's proxy since 2026-12-04, so every request reaches the app from one of Cloudflare's addresses.
/// Two things follow from that.
/// </summary>
public static class BehindCloudflare
{
    /// <summary>
    /// Cloudflare's own addresses, from https://www.cloudflare.com/ips/ (checked 2026-12-05). A request is believed to come through
    /// Cloudflare only when the connection itself comes from one of these; Cloudflare adds a range rarely, and a missing one only
    /// means those requests keep Cloudflare's address (as before this was added).
    /// </summary>
    public static readonly IReadOnlyList<string> Networks =
    [
        "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18", "108.162.192.0/18",
        "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17", "162.158.0.0/15", "104.16.0.0/13",
        "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
        "2400:cb00::/32", "2606:4700::/32", "2803:f800::/32", "2405:b500::/32", "2405:8100::/32", "2a06:98c0::/29", "2c0f:f248::/32",
    ];

    /// <summary>The shopper's address as Cloudflare saw it. Cloudflare sets this header itself, so a visitor can't choose it.</summary>
    public const string ClientHeader = "CF-Connecting-IP";

    /// <summary>
    /// 1. The shopper's address: read from <see cref="ClientHeader"/>, and only on a connection from Cloudflare. Without it every
    /// shopper had Cloudflare's address, so they shared the rate limits (10 sign-ins a minute for everyone) and the bot check got
    /// the wrong address. Nothing else is taken from Cloudflare's requests: the host stays the one the request was sent to.
    /// </summary>
    public static ForwardedHeadersOptions ClientAddress()
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor,
            ForwardedForHeaderName = ClientHeader,
            ForwardLimit = 1,
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in Networks) options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        return options;
    }

    /// <summary>
    /// 2. Pages are sent as written: <c>no-transform</c> keeps Cloudflare from adding its own scripts to them (its bot detection,
    /// which the free plan can't switch off and which the site's script policy blocks, so every page logged an error) and from
    /// rewriting e-mail addresses. Only HTML pages get it; files and data are left alone.
    /// </summary>
    public static string? CacheControlForPage(string? contentType, string? cacheControl)
    {
        if (contentType == null || !contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)) return cacheControl;
        if (string.IsNullOrWhiteSpace(cacheControl)) return "no-transform";
        return cacheControl.Contains("no-transform", StringComparison.OrdinalIgnoreCase) ? cacheControl : cacheControl + ", no-transform";
    }
}
