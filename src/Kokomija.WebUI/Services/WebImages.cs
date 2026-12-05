namespace Kokomija.Services
{
    /// <summary>
    /// Image paths stored in the database, checked against wwwroot: the web path when the file exists, null when it
    /// does not (several seeded paths never existed), so views show the sewn placeholder instead of a broken image.
    /// External (http) URLs pass through unchecked.
    /// </summary>
    public static class WebImages
    {
        public static string? Existing(IWebHostEnvironment environment, string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return null;
            if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return url;

            var webPath = "/" + url.TrimStart('~', '/');
            var fullPath = Path.Combine(environment.WebRootPath, webPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(fullPath) ? webPath : null;
        }
    }
}
