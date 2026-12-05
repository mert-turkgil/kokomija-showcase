using System.Net;
using Kokomija.Middleware;
using Kokomija.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Kokomija.Tests;

/// <summary>
/// The site behind Cloudflare: the shopper's own address (for the rate limits and the bot check) comes only from Cloudflare, and
/// pages tell Cloudflare not to add anything to them.
/// </summary>
public sealed class BehindCloudflareTests
{
    private static async Task<HttpContext> Arrive(string from, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(from);
        context.Request.Host = new HostString("kokomija.com");
        foreach (var (name, value) in headers) context.Request.Headers[name] = value;
        var step = new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(BehindCloudflare.ClientAddress()));
        await step.Invoke(context);
        return context;
    }

    [Theory]
    [InlineData("172.64.1.1")]
    [InlineData("162.158.20.5")]
    [InlineData("::ffff:104.16.0.9")]
    [InlineData("2606:4700:10::ac43:1")]
    public async Task Through_Cloudflare_the_shopper_has_their_own_address(string cloudflare)
    {
        var context = await Arrive(cloudflare, ("CF-Connecting-IP", "203.0.113.7"));

        Assert.Equal(IPAddress.Parse("203.0.113.7"), context.Connection.RemoteIpAddress);
    }

    [Fact]
    public async Task Anyone_else_cannot_choose_an_address_by_sending_the_header()
    {
        // Straight to the server, past Cloudflare: the header is the visitor's own words
        var context = await Arrive("198.51.100.20", ("CF-Connecting-IP", "203.0.113.7"));

        Assert.Equal(IPAddress.Parse("198.51.100.20"), context.Connection.RemoteIpAddress);
    }

    [Fact]
    public async Task Only_Cloudflare_s_own_header_counts()
    {
        // X-Forwarded-For is passed on from whatever the visitor sent, so Cloudflare's request can carry a made-up one
        var context = await Arrive("172.64.1.1", ("X-Forwarded-For", "192.0.2.99"));

        Assert.Equal(IPAddress.Parse("172.64.1.1"), context.Connection.RemoteIpAddress);
    }

    [Fact]
    public async Task The_host_stays_the_one_the_request_was_sent_to()
    {
        // Links in e-mails are built from the host: a forwarded one must never replace it
        var context = await Arrive("172.64.1.1", ("CF-Connecting-IP", "203.0.113.7"), ("X-Forwarded-Host", "evil.example"));

        Assert.Equal("kokomija.com", context.Request.Host.Value);
    }

    [Fact]
    public void Every_Cloudflare_range_is_read()
    {
        var options = BehindCloudflare.ClientAddress();

        Assert.Equal(BehindCloudflare.Networks.Count, options.KnownIPNetworks.Count);
        Assert.Empty(options.KnownProxies);
    }

    [Theory]
    [InlineData("text/html; charset=utf-8", "no-cache, no-store", "no-cache, no-store, no-transform")]
    [InlineData("text/html", null, "no-transform")]
    [InlineData("text/html", "", "no-transform")]
    [InlineData("TEXT/HTML; charset=utf-8", "private", "private, no-transform")]
    [InlineData("text/html", "no-store, no-transform", "no-store, no-transform")]
    [InlineData("text/css", "public,max-age=2592000", "public,max-age=2592000")]
    [InlineData("application/json", "no-store", "no-store")]
    [InlineData("image/webp", null, null)]
    [InlineData(null, "no-store", "no-store")]
    public void Only_pages_are_marked_not_to_be_changed(string? contentType, string? cacheControl, string? expected)
    {
        Assert.Equal(expected, BehindCloudflare.CacheControlForPage(contentType, cacheControl));
    }

    /// <summary>Holds the response's start-of-sending steps, so the test can run them as the server would.</summary>
    private sealed class Starting : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _callbacks = [];
        public override void OnStarting(Func<object, Task> callback, object state) => _callbacks.Insert(0, (callback, state));
        public async Task StartAsync() { foreach (var (callback, state) in _callbacks) await callback(state); }
    }

    private sealed class Production : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Kokomija";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "Production";
    }

    private static async Task<HttpContext> Answer(string path, Action<HttpResponse> page)
    {
        var context = new DefaultHttpContext();
        var response = new Starting();
        context.Features.Set<IHttpResponseFeature>(response);
        context.Request.Path = path;
        var headers = new SecurityHeadersMiddleware(c => { page(c.Response); return Task.CompletedTask; }, new ConfigurationBuilder().Build(), new Production());
        await headers.InvokeAsync(context);
        await response.StartAsync();
        return context;
    }

    [Fact]
    public async Task A_page_goes_out_marked_not_to_be_changed()
    {
        // The anti-forgery token on a page with a form sets this while the page is written
        var context = await Answer("/pl/kontakt", r => { r.ContentType = "text/html; charset=utf-8"; r.Headers.CacheControl = "no-cache, no-store"; });

        Assert.Equal("no-cache, no-store, no-transform", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Files_and_data_are_left_as_they_are()
    {
        var css = await Answer("/lib/x.css", r => { r.ContentType = "text/css"; r.Headers.CacheControl = "public,max-age=2592000"; });
        var json = await Answer("/health", r => { r.ContentType = "application/json"; r.Headers.CacheControl = "no-store"; });

        Assert.Equal("public,max-age=2592000", css.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-store", json.Response.Headers.CacheControl.ToString());
    }
}
