using Kokomija.Data.Abstract;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Search behind every product picker in the admin (js/admin/lookup.js). The catalogue will hold thousands of products, so
/// no form lists them: staff type and the database returns a few matches.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminLookupController : Controller
{
    private const int Results = 12;

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;

    public AdminLookupController(IUnitOfWork unitOfWork, ILocalizationService localizer)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
    }

    [HttpGet]
    public async Task<IActionResult> Products(string? q, [FromServices] IProductCodeFinder finder)
    {
        var term = q?.Trim();
        if (string.IsNullOrEmpty(term)) return Json(Array.Empty<object>());

        // A scanned or pasted code first (a printed QR, a product address, a SKU, a UPC or EAN), then words
        var found = await finder.FindAsync(term, Request.Host.Host, Results);
        if (found.Products.Count > 0)
            return Json(found.Products.Select(p => new { id = p.ProductId, name = p.Name, details = p.IsActive ? p.Detail : _l["AdminProducts_HiddenLabel"].ToString(), price = p.Price }));

        var products = await _unitOfWork.Products.SearchForAdminAsync(term, Results);
        return Json(products.Select(p => new { id = p.Id, name = p.Name, details = p.IsActive ? null : _l["AdminProducts_HiddenLabel"].ToString(), price = p.Price }));
    }

    /// <summary>
    /// A code from the camera, a photo or a scanner (EAN, SKU, one of the shop's printed QR codes, a product address): the products it
    /// belongs to, each with the address of its page in the panel. Used by the "Skanuj kod" window (js/admin/scan.js).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Code(string? q, [FromServices] IProductCodeFinder finder)
    {
        var search = await finder.FindAsync(q, Request.Host.Host);
        return Json(new
        {
            kind = search.Code.Kind.ToString(),
            value = search.Code.Value,
            category = search.Category,
            products = search.Products.Select(p => new
            {
                id = p.ProductId,
                name = p.Name,
                details = string.Join(" · ", new[] { p.Detail, p.IsActive ? null : _l["AdminProducts_HiddenLabel"].ToString() }.Where(s => !string.IsNullOrEmpty(s))),
                url = Url.Action("Index", "AdminProductEdit", new { id = p.ProductId })
            })
        });
    }

    /// <summary>What can be sold right now: a size and colour of a product, in stock.</summary>
    [HttpGet]
    public async Task<IActionResult> Variants(string? q, [FromServices] IProductCodeFinder finder)
    {
        var term = q?.Trim();
        if (string.IsNullOrEmpty(term)) return Json(Array.Empty<object>());

        // A code that names one size and colour (its barcode) gives that one; a pack's barcode, a printed QR or a product address
        // gives what can be sold of that product. A SKU and words go the usual way.
        var found = await finder.FindAsync(term, Request.Host.Host, Results);
        var variants = found.Code.Kind != ProductCodeKind.Text && found.Products.Count > 0
            ? await _unitOfWork.ProductVariants.SellableForAsync(found.Products.Select(p => p.ProductId).ToList(),
                found.Products.Where(p => p.Detail != null).Select(p => p.Detail!).ToList(), Results)
            : await _unitOfWork.ProductVariants.SearchForSaleAsync(await WithStoredColoursAsync(term), Results);
        return Json(variants.Select(v => new
        {
            id = v.Id,
            name = v.Product.Name,
            details = string.Join(" · ", new[] { v.Size?.Name, v.Color == null ? null : SwatchColours.LocalName(v.Color, _l) }.Where(s => !string.IsNullOrEmpty(s))),
            price = v.Price,
            stock = v.StockQuantity
        }));
    }

    // Colours are stored in English and staff type Polish, so "czarny" has to search for "Black"
    private async Task<string> WithStoredColoursAsync(string term)
    {
        var colours = (await _unitOfWork.Colors.GetAllAsync()).ToList();
        return string.Join(' ', term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word =>
            colours.FirstOrDefault(c => SwatchColours.LocalName(c, _l).Contains(word, StringComparison.OrdinalIgnoreCase))?.Name.Split(' ')[0] ?? word));
    }
}
