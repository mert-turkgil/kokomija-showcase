using Kokomija.Services;

namespace Kokomija.Middleware
{
    /// <summary>
    /// Adds security headers to all HTTP responses
    /// Implements OWASP best practices for e-commerce sites
    /// </summary>
    public class SecurityHeadersMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly IConfiguration _configuration;

        private readonly IWebHostEnvironment _environment;

        public SecurityHeadersMiddleware(RequestDelegate next, IConfiguration configuration, IWebHostEnvironment environment)
        {
            _next = next;
            _configuration = configuration;
            _environment = environment;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            // Remove server information disclosure
            context.Response.Headers.Remove("Server");
            context.Response.Headers.Remove("X-Powered-By");

            // Prevent clickjacking attacks
            context.Response.Headers.Append("X-Frame-Options", "SAMEORIGIN");

            // Prevent MIME type sniffing
            context.Response.Headers.Append("X-Content-Type-Options", "nosniff");

            // Enable XSS protection
            context.Response.Headers.Append("X-XSS-Protection", "1; mode=block");

            // Referrer Policy - control referrer information
            context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");

            // Permissions Policy (formerly Feature Policy)
            // Disable unnecessary browser features. The camera only for the panel's own pages ("Skanuj kod" reads a product's
            // code there); shop pages never use it.
            var panel = context.Request.Path.Value?.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase) == true;
            context.Response.Headers.Append("Permissions-Policy",
                "accelerometer=(), " +
                (panel ? "camera=(self), " : "camera=(), ") +
                "geolocation=(), " +
                "gyroscope=(), " +
                "magnetometer=(), " +
                "microphone=(), " +
                "payment=(self), " + // Allow payment on same origin
                "usb=()");

            // Content Security Policy: one place, appsettings.json. dotnet watch reloads the page over a local socket.
            var policy = _configuration["Security:ContentSecurityPolicy"] ?? "default-src 'self'; frame-ancestors 'self';";
            if (_environment.IsDevelopment())
                policy = policy.Replace("connect-src 'self'", "connect-src 'self' ws://localhost:* wss://localhost:*");
            context.Response.Headers.Append("Content-Security-Policy", policy);

            // Pages go out as written: Cloudflare adds nothing to them (BehindCloudflare.CacheControlForPage). Set when the response
            // starts, after the page (and the anti-forgery token's no-cache) have had their say.
            context.Response.OnStarting(() =>
            {
                var current = context.Response.Headers.CacheControl.ToString();
                var page = BehindCloudflare.CacheControlForPage(context.Response.ContentType, current);
                if (!string.IsNullOrEmpty(page) && page != current) context.Response.Headers.CacheControl = page;
                return Task.CompletedTask;
            });

            await _next(context);
        }
    }

    /// <summary>
    /// Extension method to easily add security headers middleware
    /// </summary>
    public static class SecurityHeadersMiddlewareExtensions
    {
        public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder builder)
        {
            return builder.UseMiddleware<SecurityHeadersMiddleware>();
        }
    }
}
