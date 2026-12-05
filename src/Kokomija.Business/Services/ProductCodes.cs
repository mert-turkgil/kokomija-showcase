using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Services
{
    /// <summary>What a scanned or typed code turned out to be.</summary>
    public enum ProductCodeKind
    {
        /// <summary>Nothing to look for.</summary>
        None,
        /// <summary>A barcode on goods: 8, 12, 13 or 14 digits (EAN-8, UPC-A, EAN-13, GTIN-14).</summary>
        Barcode,
        /// <summary>One of the shop's printed codes, <c>/r/{code}</c> (AdminQrLink, QrLinkController).</summary>
        PrintedCode,
        /// <summary>A product page of this shop, <c>/pl/produkt/{slug}</c> or <c>/en/product/{slug}</c>.</summary>
        ProductAddress,
        /// <summary>An old product address with its number, <c>/Product/Details/{id}</c>.</summary>
        ProductNumber,
        /// <summary>Anything else: a SKU from a label (Code 128), or words.</summary>
        Text,
    }

    public sealed record ProductCode(ProductCodeKind Kind, string Value)
    {
        /// <summary>
        /// The ways the same barcode can be written: a UPC-A (12 digits) is also the EAN-13 with a 0 in front, and a scanner may give
        /// either.
        /// </summary>
        public IReadOnlyList<string> Barcodes => Kind != ProductCodeKind.Barcode ? Array.Empty<string>()
            : Value.Length == 12 ? new[] { Value, "0" + Value }
            : Value.Length == 13 && Value[0] == '0' ? new[] { Value, Value[1..] }
            : new[] { Value };
    }

    /// <summary>
    /// Reads what a camera, a photo, a scanner or a person gave: a barcode, a SKU, one of the shop's printed QR codes or a product
    /// address. Only addresses of this shop count as addresses; any other address is just text.
    /// </summary>
    public static class ProductCodes
    {
        /// <summary>The shop's own hosts; the one the request came to is added by the caller.</summary>
        public static readonly IReadOnlyList<string> ShopHosts = new[] { "kokomija.com", "www.kokomija.com", "localhost" };

        public static ProductCode Read(string? text, string? ownHost = null)
        {
            var value = (text ?? string.Empty).Trim();
            if (value.Length == 0 || value.Length > 500) return new(ProductCodeKind.None, string.Empty);

            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                var ours = ShopHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
                    || (ownHost != null && string.Equals(uri.Host, ownHost, StringComparison.OrdinalIgnoreCase));
                return (ours ? FromPath(uri.AbsolutePath, uri.Query) : null) ?? new(ProductCodeKind.Text, value);
            }
            if (value.StartsWith('/'))
            {
                var query = value.IndexOf('?');
                return FromPath(query < 0 ? value : value[..query], query < 0 ? string.Empty : value[query..]) ?? new(ProductCodeKind.Text, value);
            }

            var digits = Gtin.Clean(value);
            if (digits is { Length: 8 or 12 or 13 or 14 } && digits.All(char.IsAsciiDigit)) return new(ProductCodeKind.Barcode, digits);
            return new(ProductCodeKind.Text, value);
        }

        private static ProductCode? FromPath(string path, string query)
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
            if (parts.Length == 2 && parts[0].Equals("r", StringComparison.OrdinalIgnoreCase))
                return new(ProductCodeKind.PrintedCode, parts[1]);
            if (parts.Length == 3 && (parts[1].Equals("produkt", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("product", StringComparison.OrdinalIgnoreCase)))
                return new(ProductCodeKind.ProductAddress, parts[2]);
            if (parts.Length >= 2 && parts[0].Equals("Product", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("Details", StringComparison.OrdinalIgnoreCase))
            {
                var id = parts.Length > 2 ? parts[2] : System.Web.HttpUtility.ParseQueryString(query)["id"];
                if (int.TryParse(id, out var number) && number > 0) return new(ProductCodeKind.ProductNumber, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return null;
        }
    }

    /// <param name="Detail">The SKU of the size and colour the code belongs to, when it is one of them.</param>
    public sealed record FoundProduct(int ProductId, string Name, bool IsActive, string? Detail, decimal Price);

    /// <param name="Category">A printed code that leads to a category rather than a product: its name.</param>
    public sealed record CodeSearch(ProductCode Code, IReadOnlyList<FoundProduct> Products, string? Category = null);

    /// <summary>Finds the products a code belongs to, straight in the database: fast however large the catalogue is.</summary>
    public interface IProductCodeFinder
    {
        Task<CodeSearch> FindAsync(string? text, string? ownHost = null, int take = 10);
    }

    public class ProductCodeFinder : IProductCodeFinder
    {
        private readonly IUnitOfWork _unitOfWork;

        public ProductCodeFinder(IUnitOfWork unitOfWork) => _unitOfWork = unitOfWork;

        public async Task<CodeSearch> FindAsync(string? text, string? ownHost = null, int take = 10)
        {
            var code = ProductCodes.Read(text, ownHost);
            var variants = _unitOfWork.Repository<ProductVariant>().Query().AsNoTracking();
            var products = _unitOfWork.Repository<Product>().Query().AsNoTracking();
            var hits = new List<(int ProductId, string? Detail)>();
            string? category = null;

            switch (code.Kind)
            {
                case ProductCodeKind.Barcode:
                    var barcodes = code.Barcodes.ToList();
                    hits.AddRange((await variants.Where(v => v.EanCode != null && barcodes.Contains(v.EanCode))
                            .Select(v => new { v.ProductId, v.SKU }).Take(take).ToListAsync())
                        .Select(v => (v.ProductId, (string?)v.SKU)));
                    hits.AddRange((await products.Where(p => p.EanCode != null && barcodes.Contains(p.EanCode))
                            .Select(p => p.Id).Take(take).ToListAsync())
                        .Select(id => (id, (string?)null)));
                    break;

                case ProductCodeKind.Text:
                    // A SKU from a label; the database compares without minding case
                    hits.AddRange((await variants.Where(v => v.SKU == code.Value)
                            .Select(v => new { v.ProductId, v.SKU }).Take(take).ToListAsync())
                        .Select(v => (v.ProductId, (string?)v.SKU)));
                    break;

                case ProductCodeKind.PrintedCode:
                    var link = await _unitOfWork.Repository<QrLink>().Query().AsNoTracking()
                        .Where(l => l.Code == code.Value)
                        .Select(l => new { l.ProductId, Category = l.Category != null ? l.Category.Name : null })
                        .FirstOrDefaultAsync();
                    if (link?.ProductId is int linked) hits.Add((linked, null));
                    else category = link?.Category;
                    break;

                case ProductCodeKind.ProductAddress:
                    var slug = code.Value;
                    hits.AddRange((await products.Where(p => p.Slug == slug || p.Translations.Any(t => t.Slug == slug))
                            .Select(p => p.Id).Take(take).ToListAsync())
                        .Select(id => (id, (string?)null)));
                    break;

                case ProductCodeKind.ProductNumber:
                    var number = int.Parse(code.Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (await products.AnyAsync(p => p.Id == number)) hits.Add((number, null));
                    break;
            }

            if (hits.Count == 0) return new(code, Array.Empty<FoundProduct>(), category);

            // One row per product: a code on a size and colour names that SKU
            var ids = hits.Select(h => h.ProductId).Distinct().ToList();
            var names = await products.Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.IsActive, p.Price })
                .ToDictionaryAsync(p => p.Id);
            var found = ids.Where(names.ContainsKey)
                .Select(id => new FoundProduct(id, names[id].Name, names[id].IsActive, hits.First(h => h.ProductId == id).Detail, names[id].Price))
                .OrderByDescending(p => p.IsActive).ThenBy(p => p.Name, StringComparer.CurrentCulture)
                .Take(take)
                .ToList();
            return new(code, found, category);
        }
    }
}
