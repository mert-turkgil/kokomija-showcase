using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Kokomija.Middleware
{
    /// <summary>
    /// Serves the Brotli or gzip copy that publishing makes of each text file under wwwroot (css/shop.css.br beside
    /// css/shop.css) to a browser that accepts it. Those are compressed once, at the highest level, when the site is published;
    /// without this, UseStaticFiles sent the plain file and the response compression squeezed it again on every request, at its
    /// fastest level (shop.css: 38 KB instead of 21). Runs just before UseStaticFiles; locally there are no copies and nothing changes.
    /// </summary>
    public static class PrecompressedStaticFiles
    {
        private static readonly (string Encoding, string Suffix)[] Encodings = [("br", ".br"), ("gzip", ".gz")];
        private static readonly string[] TextFiles = [".css", ".js", ".mjs", ".svg", ".json", ".txt", ".xml"];

        public static IApplicationBuilder UsePrecompressedStaticFiles(this IApplicationBuilder app, IWebHostEnvironment environment)
        {
            var files = environment.WebRootFileProvider;
            return app.Use(async (context, next) =>
            {
                var request = context.Request;
                var path = request.Path.Value;
                if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
                    && path != null
                    && TextFiles.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                    && !request.Headers.ContainsKey(HeaderNames.Range))
                {
                    var accepted = request.Headers.AcceptEncoding.ToString();
                    foreach (var (encoding, suffix) in Encodings)
                    {
                        if (!Accepts(accepted, encoding) || !files.GetFileInfo(path + suffix).Exists)
                            continue;
                        context.Response.Headers.ContentEncoding = encoding;
                        context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
                        request.Path = path + suffix;
                        break;
                    }
                }
                await next();
            });
        }

        /// <summary>Whether an Accept-Encoding header takes an encoding (listed, and not with q=0).</summary>
        public static bool Accepts(string acceptEncoding, string encoding)
        {
            foreach (var part in acceptEncoding.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pieces = part.Split(';', StringSplitOptions.TrimEntries);
                if (!pieces[0].Equals(encoding, StringComparison.OrdinalIgnoreCase))
                    continue;
                var refused = pieces.Skip(1).Any(p => p.Replace(" ", "") is "q=0" or "q=0.0" or "q=0.00" or "q=0.000");
                return !refused;
            }
            return false;
        }

        /// <summary>The type of the file a copy was made from: css/shop.css.br is text/css.</summary>
        public sealed class ContentTypes : IContentTypeProvider
        {
            private readonly FileExtensionContentTypeProvider _types = new();

            public bool TryGetContentType(string subpath, out string contentType)
            {
                foreach (var (_, suffix) in Encodings)
                {
                    if (subpath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                        && TextFiles.Contains(Path.GetExtension(subpath[..^suffix.Length]), StringComparer.OrdinalIgnoreCase))
                    {
                        subpath = subpath[..^suffix.Length];
                        break;
                    }
                }
                return _types.TryGetContentType(subpath, out contentType!);
            }
        }
    }
}
