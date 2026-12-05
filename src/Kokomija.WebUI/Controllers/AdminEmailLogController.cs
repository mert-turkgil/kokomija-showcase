using System.Globalization;
using System.Net;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers;

/// <summary>
/// Wysłane e-maile: every e-mail the shop tried to send (<see cref="EmailLog"/>). It answers "did the customer get it?":
/// a refused one shows what the mail server said and can be sent again for a week; a sent one was taken by the server.
/// Nothing here can be changed or deleted. A message's text is never shown, so a password link can't leak from here.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminEmailLogController : Controller
{
    private const int PageSize = 50;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IEmailService _email;
    private readonly ILocalizationService _l;
    private readonly IConfiguration _configuration;
    private readonly UserManager<ApplicationUser> _users;
    private readonly IAdminWorkService _work;

    public AdminEmailLogController(IUnitOfWork unitOfWork, IEmailService email, ILocalizationService l, IConfiguration configuration,
        UserManager<ApplicationUser> users, IAdminWorkService work)
    {
        _unitOfWork = unitOfWork;
        _email = email;
        _l = l;
        _configuration = configuration;
        _users = users;
        _work = work;
    }

    public async Task<IActionResult> Index(string? tab, int page = 1)
    {
        tab = tab == "failed" ? "failed" : "all";
        var now = DateTime.UtcNow;
        var resendFrom = now - EmailKinds.ResendWindow;
        var rows = _unitOfWork.Repository<EmailLog>().Query().AsNoTracking();
        var failed = rows.Where(e => e.Status == EmailLogStatus.Failed && e.ResentAt == null);
        var shown = tab == "failed" ? failed : rows;

        var model = new AdminEmailLogViewModel
        {
            Tab = tab,
            All = await rows.CountAsync(),
            Failed = await failed.CountAsync(),
            Resendable = await failed.CountAsync(e => e.Body != null && !e.Sensitive && e.CreatedAt >= resendFrom),
            Server = ServerLine(),
            Me = (await _users.GetUserAsync(User))?.Email
        };
        model.Pages = Math.Max(1, (int)Math.Ceiling((tab == "failed" ? model.Failed : model.All) / (double)PageSize));
        model.Page = Math.Clamp(page, 1, model.Pages);
        model.Rows = await shown.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Skip((model.Page - 1) * PageSize).Take(PageSize)
            .Select(e => new AdminEmailLogRow(e.Id, e.CreatedAt, e.Recipient, e.Subject, e.Kind, e.Status, e.Error, e.ResentAt, e.Developer,
                e.Status == EmailLogStatus.Failed && e.ResentAt == null && e.Body != null && !e.Sensitive && e.CreatedAt >= resendFrom,
                e.Sensitive))
            .ToListAsync();
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Resend(int id, string? tab, int page = 1)
    {
        var result = await _email.ResendAsync(id);
        Say(result.Sent, !result.Found ? _l["AdminEmailLog_CannotResend"]
            : result.Sent ? _l["AdminEmailLog_Resent"]
            : string.Format(_l["AdminEmailLog_ResendFailed"], result.Error));
        _work.Forget();
        return RedirectToAction(nameof(Index), new { tab, page });
    }

    /// <summary>After the mail server is fixed: every refused message of the week, oldest first.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendAll()
    {
        var from = DateTime.UtcNow - EmailKinds.ResendWindow;
        var ids = await _unitOfWork.Repository<EmailLog>().Query().AsNoTracking()
            .Where(e => e.Status == EmailLogStatus.Failed && e.ResentAt == null && e.Body != null && !e.Sensitive && e.CreatedAt >= from)
            .OrderBy(e => e.CreatedAt).Select(e => e.Id).Take(200).ToListAsync();

        int sent = 0, refused = 0;
        string? lastError = null;
        foreach (var id in ids)
        {
            var result = await _email.ResendAsync(id);
            if (result.Sent) sent++;
            else if (result.Found) { refused++; lastError = result.Error; }

            // Three refusals before anything went through: the server is still down, and trying the rest won't help
            if (sent == 0 && refused >= 3) break;
        }

        Say(refused == 0, ids.Count == 0 ? _l["AdminEmailLog_NothingToResend"]
            : refused == 0 ? string.Format(_l[Plurals.Key("AdminEmailLog_ResentAll", sent, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)], sent)
            : string.Format(_l["AdminEmailLog_ResentSome"], sent, refused, lastError));
        _work.Forget();
        return RedirectToAction(nameof(Index), new { tab = refused > 0 ? "failed" : null });
    }

    /// <summary>A short message to an address staff choose (their own by default): the quickest way to see whether mail works.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Test(string? to)
    {
        var address = string.IsNullOrWhiteSpace(to) ? (await _users.GetUserAsync(User))?.Email : to.Trim();
        if (string.IsNullOrWhiteSpace(address) || !System.Net.Mail.MailAddress.TryCreate(address, out _))
        {
            Say(false, _l["AdminEmailLog_TestNeedsAddress"]);
            return RedirectToAction(nameof(Index));
        }

        var when = ShopClock.Now().ToString("d MMMM yyyy, HH:mm", CultureInfo.GetCultureInfo("pl-PL"));
        var body = "<div style=\"font-family: Arial, sans-serif; max-width: 600px; width: 100%; margin: 0 auto; color: #15232D;\">"
            + $"<h2 style=\"color: #2C5F7E;\">{WebUtility.HtmlEncode(_l["AdminEmailLog_TestTitle"])}</h2>"
            + $"<p>{WebUtility.HtmlEncode(string.Format(_l["AdminEmailLog_TestText"], when))}</p></div>";
        try
        {
            await _email.SendEmailAsync(address, _l["AdminEmailLog_TestSubject"], body, null, EmailKinds.Test);
            Say(true, string.Format(_l["AdminEmailLog_TestSent"], address));
        }
        catch (Exception ex)
        {
            // The server's own words, untranslated: they tell a wrong password from a server that is down
            Say(false, string.Format(_l["AdminEmailLog_TestFailed"], address, EmailKinds.Describe(ex)));
        }
        _work.Forget();
        return RedirectToAction(nameof(Index));
    }

    // Where mail goes out: the server and the sender's address, never the password
    private string? ServerLine()
    {
        var host = _configuration["Email:CustomerSmtp:Host"];
        if (string.IsNullOrWhiteSpace(host)) return null;
        var port = _configuration["Email:CustomerSmtp:Port"];
        var from = _configuration["Email:CustomerSmtp:FromEmail"];
        return string.Format(_l["AdminEmailLog_Server"], string.IsNullOrEmpty(port) ? host : $"{host}:{port}", from);
    }

    private void Say(bool ok, string message) => TempData[ok ? "EmailLogNotice" : "EmailLogError"] = message;
}
