using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// Where a printed code leads (/r/{code}). It counts the scan and sends the visitor on. A printed code lives for years, so
/// one that was switched off, or whose product is gone, opens the shop instead of an error.
/// </summary>
[AllowAnonymous]
[Route("r")]
public class QrLinkController : Controller
{
    private readonly IUnitOfWork _unitOfWork;

    public QrLinkController(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    [HttpGet("{code}")]
    public async Task<IActionResult> Open(string code, [FromServices] ILocalizedUrlService urls)
    {
        var link = (await _unitOfWork.Repository<QrLink>().FindAsync(l => l.Code == code, l => l.Product!, l => l.Category!, l => l.Coupon!)).FirstOrDefault();
        if (link is not { IsActive: true }) return RedirectToAction("Index", "Home");

        link.ScanCount++;
        link.LastScanAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        // The cart and the checkout check the coupon's rules as usual
        if (link.Coupon is { IsActive: true }) HttpContext.Session.SetString("AppliedCouponCode", link.Coupon.Code);

        if (link.Product is { IsActive: true }) return RedirectToAction("Details", "Product", new { id = link.Product.Id });
        if (link.Category is { IsActive: true, IsDeleted: false }) return Redirect(urls.GetCategoryUrl(link.Category.Slug));
        return RedirectToAction("Index", "Home");
    }
}
