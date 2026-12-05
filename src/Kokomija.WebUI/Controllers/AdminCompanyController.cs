using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Kokomija.Controllers;

/// <summary>The shop's company details: one form, read by the footer, contact page, documents and e-mails.</summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminCompanyController : Controller
{
    private const int MaxLength = 300;

    private readonly ICompanyProfileService _company;
    private readonly INIPValidationService _nip;
    private readonly ILocalizationService _l;

    public AdminCompanyController(ICompanyProfileService company, INIPValidationService nip, ILocalizationService localizer)
    {
        _company = company;
        _nip = nip;
        _l = localizer;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var saved = await _company.GetAsync();
        return View(new AdminCompanyFormViewModel
        {
            LegalName = saved.LegalName,
            Address = saved.Address,
            Nip = saved.Nip,
            Regon = saved.Regon,
            Krs = saved.Krs,
            ShareCapital = saved.ShareCapital,
            Phone = saved.Phone,
            ReturnsAddress = saved.ReturnsAddress,
            Missing = saved.Missing
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(AdminCompanyFormViewModel input)
    {
        input.Errors = new();
        var nip = Digits(input.Nip);

        if (nip.Length > 0 && !NIPValidationService.IsValidNip(nip))
            input.Errors[nameof(input.Nip)] = _l["AdminCompany_NipInvalid"];

        foreach (var (name, value) in new[]
        {
            (nameof(input.LegalName), input.LegalName), (nameof(input.Address), input.Address), (nameof(input.Regon), input.Regon),
            (nameof(input.Krs), input.Krs), (nameof(input.ShareCapital), input.ShareCapital), (nameof(input.Phone), input.Phone),
            (nameof(input.ReturnsAddress), input.ReturnsAddress)
        })
        {
            if (value?.Length > MaxLength)
                input.Errors[name] = _l["AdminCompany_TooLong"];
        }

        if (input.Errors.Count > 0)
        {
            input.Missing = (await _company.GetAsync()).Missing;
            return View(nameof(Index), input);
        }

        await _company.SaveAsync(new CompanyProfile
        {
            LegalName = input.LegalName,
            Address = input.Address,
            Nip = nip,
            Regon = Digits(input.Regon),
            Krs = Digits(input.Krs),
            ShareCapital = input.ShareCapital,
            Phone = input.Phone,
            ReturnsAddress = input.ReturnsAddress
        });

        TempData["CompanyNotice"] = _l["AdminCompany_Saved"];
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Fills the form from the Ministry of Finance's public register. Nothing is saved: the owner reads it and presses Save.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    [NotRecorded]   // changes nothing the team needs to see
    public async Task<IActionResult> Lookup(string? nip)
    {
        var digits = Digits(nip);
        if (!NIPValidationService.IsValidNip(digits))
            return Json(new { success = false, message = _l["AdminCompany_NipInvalid"].ToString() });

        var subject = await _nip.LookupAsync(digits);
        if (subject == null)
            return Json(new { success = false, message = _l["AdminCompany_LookupFailed"].ToString() });

        return Json(new
        {
            success = true,
            message = _l["AdminCompany_LookupDone"].ToString(),
            legalName = subject.Name,
            address = subject.WorkingAddress ?? subject.ResidenceAddress,
            regon = subject.Regon,
            krs = subject.Krs
        });
    }

    private static string Digits(string? value) => new((value ?? string.Empty).Where(char.IsDigit).ToArray());
}
