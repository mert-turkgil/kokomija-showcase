using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Support;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Kokomija.Controllers;

/// <summary>The shop's side of support: an inbox, one conversation at a time, answered from here.</summary>
[Authorize(Roles = StaffRoles.Service)]
public class AdminSupportController : Controller
{
    private const int PageSize = 20;
    private const long MaxUpload = (SupportService.MaxPhotos * SupportService.MaxPhotoBytes) + (1024 * 1024);

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISupportService _support;
    private readonly ISupportNotifier _notify;
    private readonly IAdminWorkService _work;
    private readonly ILocalizationService _l;
    private readonly UserManager<ApplicationUser> _users;

    public AdminSupportController(IUnitOfWork unitOfWork, ISupportService support, ISupportNotifier notify, IAdminWorkService work,
        ILocalizationService localizer, UserManager<ApplicationUser> users)
    {
        _unitOfWork = unitOfWork;
        _support = support;
        _notify = notify;
        _work = work;
        _l = localizer;
        _users = users;
    }

    public async Task<IActionResult> Index(string tab = "waiting", int page = 1)
    {
        var status = tab switch
        {
            "answered" => SupportStatus.WaitingForCustomer,
            "closed" => SupportStatus.Closed,
            _ => SupportStatus.WaitingForShop
        };

        var tickets = _unitOfWork.Repository<SupportTicket>();
        var waiting = await tickets.CountAsync(t => t.Status == SupportStatus.WaitingForShop);
        var answered = await tickets.CountAsync(t => t.Status == SupportStatus.WaitingForCustomer);
        var closed = await tickets.CountAsync(t => t.Status == SupportStatus.Closed);
        var inTab = status == SupportStatus.WaitingForShop ? waiting : status == SupportStatus.WaitingForCustomer ? answered : closed;

        var pages = Math.Max(1, (int)Math.Ceiling(inTab / (double)PageSize));
        page = Math.Clamp(page, 1, pages);

        var rows = await tickets.GetPageAsync(t => t.Status == status, t => t.LastMessageAt, (page - 1) * PageSize, PageSize, t => t.User!);

        return View(new AdminSupportListViewModel
        {
            Tab = tab is "answered" or "closed" ? tab : "waiting",
            Waiting = waiting,
            Answered = answered,
            Closed = closed,
            Page = page,
            Pages = pages,
            Tickets = rows.Select(t => new AdminSupportRow(t.Id, t.Subject, t.Category, CustomerOf(t), t.Status, t.LastMessageAt, ClockFor(t))).ToList()
        });
    }

    public async Task<IActionResult> Ticket(int id)
    {
        var ticket = await _unitOfWork.Repository<SupportTicket>().FirstOrDefaultAsync(t => t.Id == id, t => t.User!, t => t.Order!);
        if (ticket == null) return NotFound();

        return View(new AdminSupportTicketViewModel
        {
            Id = ticket.Id,
            Subject = ticket.Subject,
            Category = ticket.Category,
            Status = ticket.Status,
            Customer = CustomerOf(ticket),
            CustomerEmail = ticket.User?.Email ?? ticket.GuestEmail,
            OrderId = ticket.OrderId,
            OrderNumber = ticket.Order?.OrderNumber,
            DaysLeft = ClockFor(ticket),
            Messages = await _support.ThreadAsync(id)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    [RequestSizeLimit(MaxUpload)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
    public async Task<IActionResult> Reply(int id, string? text, List<IFormFile>? photos)
    {
        var ticket = await _unitOfWork.Repository<SupportTicket>().FirstOrDefaultAsync(t => t.Id == id, t => t.User!);
        if (ticket == null) return NotFound();

        var plain = ReviewText.ToPlain(text);
        if (plain.Length < 2 || plain.Length > SupportService.MaxTextLength)
        {
            TempData["SupportError"] = _l["Support_TextHint"];
            return RedirectToAction(nameof(Ticket), new { id });
        }

        var staff = await _users.GetUserAsync(User);
        var name = string.IsNullOrWhiteSpace(staff?.FirstName) ? _l["AdminSupport_ShopName"] : staff.FirstName.Trim();

        try
        {
            await _support.AddMessageAsync(ticket, fromStaff: true, name, plain, photos);
            await _notify.ToCustomerAsync(ticket, plain);
            _work.Forget();
            TempData["SupportNotice"] = _l["AdminSupport_Sent"];
        }
        catch (InvalidDataException)
        {
            TempData["SupportError"] = _l["Support_PhotoRefused"];
        }
        return RedirectToAction(nameof(Ticket), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Close(int id, bool closed = true)
    {
        var ticket = await _unitOfWork.Repository<SupportTicket>().GetByIdAsync(id);
        if (ticket == null) return NotFound();

        await _support.SetClosedAsync(ticket, closed);
        _work.Forget();
        TempData["SupportNotice"] = _l[closed ? "AdminSupport_ClosedDone" : "AdminSupport_ReopenedDone"];
        return RedirectToAction(nameof(Ticket), new { id });
    }

    private string CustomerOf(SupportTicket ticket)
    {
        var name = $"{ticket.User?.FirstName} {ticket.User?.LastName}".Trim();
        if (name.Length > 0) return name;
        return ticket.GuestName ?? ticket.User?.Email ?? ticket.GuestEmail ?? _l["AdminReviews_NoCustomer"];
    }

    // Only an open complaint runs against the legal deadline
    private static int? ClockFor(SupportTicket ticket) =>
        ticket.Category == SupportCategories.Complaint && ticket.Status != SupportStatus.Closed
            ? SupportCategories.DaysLeft(ticket.CreatedAt, DateTime.UtcNow)
            : null;
}
