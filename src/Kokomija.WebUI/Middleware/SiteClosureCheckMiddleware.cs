using Kokomija.Services;
using Kokomija.Data.Abstract;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Middleware
{
    /// <summary>
    /// Middleware to check if site is closed and block non-ROOT users
    /// </summary>
    public class SiteClosureCheckMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<SiteClosureCheckMiddleware> _logger;

        public SiteClosureCheckMiddleware(RequestDelegate next, ILogger<SiteClosureCheckMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context, IUnitOfWork unitOfWork, UserManager<Entity.ApplicationUser> userManager)
        {
            // Skip middleware for static files and specific paths
            var path = context.Request.Path.Value?.ToLower() ?? string.Empty;
            
            if (path.StartsWith("/css") || 
                path.StartsWith("/js") || 
                path.StartsWith("/lib") || 
                path.StartsWith("/images") ||
                path.StartsWith("/uploads") ||
                path.StartsWith("/favicon.ico") ||
                path.StartsWith("/api/stripewebhook") ||
                path.StartsWith("/admin") ||  // Allow admin panel access
                path.StartsWith("/signin-") ||  // Skip OAuth callbacks (Google, Facebook, etc.)
                path.StartsWith("/account/externallogi") ||  // Skip external login callback
                path.StartsWith("/home/status/") ||  // the re-executed 503 page itself
                path.StartsWith("/en/in-maintenance") ||  // English maintenance page
                path.StartsWith("/pl/w-trakcie-konserwacji"))  // Polish maintenance page
            {
                await _next(context);
                return;
            }

            // Check if site is closed: asked on every page and never kept, so the kill switch acts at once. One small question
            // to the database (it used to read the whole closure history)
            var closed = await unitOfWork.SiteClosures.Query().AnyAsync(sc => sc.IsClosed);

            if (closed)
            {
                // Check if user is ROOT or ADMIN
                var isAdminOrRoot = false;
                var currentUserName = "Anonymous";
                
                if (context.User?.Identity?.IsAuthenticated == true)
                {
                    var userName = context.User.Identity.Name;
                    if (!string.IsNullOrEmpty(userName))
                    {
                        currentUserName = userName;
                        var user = await userManager.FindByNameAsync(userName);
                        if (user != null)
                        {
                            // Staff (Root, Admin, Editor) keep working in the panel while the shop is closed
                            var roles = await userManager.GetRolesAsync(user);
                            isAdminOrRoot = StaffRoles.AnyStaff(roles);

                            if (isAdminOrRoot)
                            {
                                _logger.LogInformation("Staff user {User} ({Roles}) accessing {Path} - full access granted",
                                    currentUserName, string.Join(",", roles), path);
                            }
                        }
                        else
                        {
                            _logger.LogWarning("User {UserName} authenticated but not found in UserManager", userName);
                        }
                    }
                }
                else
                {
                    _logger.LogDebug("User not authenticated. IsAuthenticated: {IsAuth}, Path: {Path}", 
                        context.User?.Identity?.IsAuthenticated ?? false, path);
                }

                // If user is Admin/Root, allow full site access
                if (isAdminOrRoot)
                {
                    await _next(context);
                    return;
                }

                // Block non-ADMIN/ROOT users
                // Allow access to login page and maintenance login
                // Support culture-prefixed routes like /en/login, /pl/login
                if (path.StartsWith("/account/login") || 
                    path.StartsWith("/account/logout") ||
                    path.StartsWith("/account/maintenancelogin") ||
                    path.StartsWith("/home/maintenance") || 
                    path.StartsWith("/en/in-maintenance") ||
                    path.StartsWith("/pl/w-trakcie-konserwacji") ||
                    path.Contains("/login") ||  // Catch culture-prefixed login routes (English)
                    path.Contains("/logout") || // Catch culture-prefixed logout routes (English)
                    path.Contains("/logowanie") || // Polish login
                    path.Contains("/wyloguj"))   // Polish logout
                {
                    await _next(context);
                    return;
                }

                _logger.LogWarning("Site is closed. Blocking request from {IP} to {Path}", 
                    context.Connection.RemoteIpAddress, 
                    context.Request.Path);

                // A bare 503: page requests get the maintenance view at the same address and in its language
                // (UseStatusCodePagesWithReExecute → HomeController.Status), API and script calls just the status
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.CacheControl = "no-store";
                // Stop the pipeline: the status page middleware writes the page
                return;
            }

            await _next(context);
        }
    }
}
