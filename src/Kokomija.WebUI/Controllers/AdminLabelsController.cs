using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Barcode labels for one product: staff choose how many of each size and colour, and a layout (an A4 sheet of 3×8 labels,
/// or one label at a time on a thermal printer, 58×40 or 50×30 mm). The print page is plain HTML with SVG bars, printed by
/// the browser. A size and colour without a valid EAN-13 gets a Code 128 of its SKU instead, and the page says so.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
[Route("AdminLabels/{productId:int}")]
public class AdminLabelsController : Controller
{
    public const int MaxLabels = 500;
    public static readonly string[] Layouts = { "a4", "t58", "t50" };

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;

    public AdminLabelsController(IUnitOfWork unitOfWork, ILocalizationService localizer)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(int productId)
    {
        var model = await LoadAsync(productId);
        return model == null ? NotFound() : View(model);
    }

    [HttpPost("print")]
    [ValidateAntiForgeryToken]
    [NotRecorded]   // changes nothing the team needs to see
    public async Task<IActionResult> Print(int productId, string? layout, bool showPrice)
    {
        var model = await LoadAsync(productId);
        if (model == null) return NotFound();

        layout = Layouts.Contains(layout) ? layout! : "a4";
        model.Layout = layout;
        model.ShowPrice = showPrice;

        var labels = new List<PrintLabel>();
        foreach (var row in model.Rows)
        {
            var typed = Request.Form[$"Qty_{row.VariantId}"].ToString();
            var count = int.TryParse(typed, out var n) ? n : 0;
            model.Quantities[row.VariantId] = count;
            if (count is < 0 or > MaxLabels)
            {
                model.Error = string.Format(_l["AdminLabels_CountInvalid"], MaxLabels);
                return View("Index", model);
            }
            for (var i = 0; i < count; i++) labels.Add(Label(model, row));
        }

        if (labels.Count == 0)
        {
            model.Error = _l["AdminLabels_NoneChosen"];
            return View("Index", model);
        }
        if (labels.Count > MaxLabels)
        {
            model.Error = string.Format(_l["AdminLabels_TooMany"], MaxLabels, labels.Count);
            return View("Index", model);
        }

        return View("Print", new AdminLabelPrintViewModel
        {
            ProductId = productId,
            ProductName = model.ProductName,
            Layout = layout,
            Labels = labels,
            Fallbacks = labels.Count(l => l.Fallback)
        });
    }

    private PrintLabel Label(AdminLabelsViewModel product, LabelRow row)
    {
        var details = string.Join(" · ", new[] { row.Colour, row.Size, product.PackSize > 1 ? string.Format(_l["Draft_PackN"], product.PackSize) : null }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var price = product.ShowPrice ? row.Price.ToString("C2", CultureInfo.GetCultureInfo("pl-PL")) : null;

        if (Barcodes.Ean13Digits(row.Ean) is string digits)
            return new PrintLabel(product.ProductName, details, price, Barcodes.Ean13Svg(digits, digits), row.Sku, false);

        // No usable EAN: the SKU still scans in the shop's own pickers
        return new PrintLabel(product.ProductName, details, price, Barcodes.Code128Svg(row.Sku, row.Sku, withText: false), row.Sku, true);
    }

    private async Task<AdminLabelsViewModel?> LoadAsync(int productId)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(productId, p => p.Variants);
        if (product == null) return null;

        var sizes = (await _unitOfWork.Sizes.GetAllAsync()).ToDictionary(s => s.Id);
        var colours = (await _unitOfWork.Colors.GetAllAsync()).ToDictionary(c => c.Id);
        var rows = product.Variants
            .OrderBy(v => v.ColorId.HasValue && colours.TryGetValue(v.ColorId.Value, out var c) ? c.DisplayOrder : int.MaxValue)
            .ThenBy(v => v.SizeId.HasValue && sizes.TryGetValue(v.SizeId.Value, out var s) ? s.DisplayOrder : int.MaxValue)
            .Select(v =>
            {
                var colour = v.ColorId.HasValue && colours.TryGetValue(v.ColorId.Value, out var c) ? c : null;
                var size = v.SizeId.HasValue && sizes.TryGetValue(v.SizeId.Value, out var s) ? s.Name : string.Empty;
                var ean = v.EanCode ?? product.EanCode;
                return new LabelRow(v.Id, colour != null ? SwatchColours.LocalName(colour, _l) : string.Empty, colour?.HexCode, size, v.SKU,
                    ean, v.EanCode == null && product.EanCode != null, Barcodes.Ean13Digits(ean) != null, v.Price > 0 ? v.Price : product.Price);
            })
            .ToList();

        return new AdminLabelsViewModel
        {
            ProductId = product.Id,
            ProductName = product.Name,
            PackSize = product.PackSize,
            Rows = rows
        };
    }
}
