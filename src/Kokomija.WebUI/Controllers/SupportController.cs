using System.Security.Claims;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Support;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Kokomija.Controllers;

/// <summary>
/// The customer's side of a support conversation. Signed in, under Konto; as a guest, through the secret link in the e-mail
/// the contact form sends. Either way, a ticket only opens for the person it belongs to.
/// </summary>
public class SupportController : Controller
{
    private const long MaxUpload = (SupportService.MaxPhotos * SupportService.MaxPhotoBytes) + (1024 * 1024);

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISupportService _support;
    private readonly ISupportNotifier _notify;
    private readonly ILocalizationService _l;
    private readonly UserManager<ApplicationUser> _users;
    private readonly ILogger<SupportController> _logger;

    public SupportController(IUnitOfWork unitOfWork, ISupportService support, ISupportNotifier notify, ILocalizationService localizer,
        UserManager<ApplicationUser> users, ILogger<SupportController> logger)
    {
        _unitOfWork = unitOfWork;
        _support = support;
        _notify = notify;
        _l = localizer;
        _users = users;
        _logger = logger;
    }

    private string? UserId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [Authorize]
    public async Task<IActionResult> Index()
    {
        var userId = UserId;
        var tickets = (await _unitOfWork.Repository<SupportTicket>().FindAsync(t => t.UserId == userId))
            .OrderByDescending(t => t.LastMessageAt)
            .Select(t => new SupportRow(t.Id, t.Subject, t.Category, t.Status, t.LastMessageAt))
            .ToList();
        return View(tickets);
    }

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> New(int? orderId = null) => View(await FormAsync(new SupportFormViewModel { OrderId = orderId }));

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    [RequestSizeLimit(MaxUpload)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
    public async Task<IActionResult> Create(SupportFormViewModel input, List<IFormFile>? photos)
    {
        var user = await _users.GetUserAsync(User);
        if (user == null) return Challenge();

        var subject = ReviewText.ToPlain(input.Subject);
        var text = ReviewText.ToPlain(input.Text);
        if (subject.Length < 3 || subject.Length > 200) input.Errors["Subject"] = _l["Support_SubjectHint"];
        if (text.Length < 5 || text.Length > SupportService.MaxTextLength) input.Errors["Text"] = _l["Support_TextHint"];

        // Only the customer's own order can be attached
        var orderId = input.OrderId;
        if (orderId != null && !await _unitOfWork.Orders.AnyAsync(o => o.Id == orderId && o.UserId == user.Id)) orderId = null;

        if (input.Errors.Count > 0) return View(nameof(New), await FormAsync(input));

        try
        {
            var ticket = await _support.CreateAsync(
                new NewSupportTicket(user.Id, null, null, NameOf(user), subject, input.Category, orderId, text), photos);
            ticket.User = user;
            await _notify.ToShopAsync(ticket, text);
            TempData["SuccessMessage"] = _l["Support_Sent"];
            return RedirectToAction(nameof(Ticket), new { id = ticket.Id });
        }
        catch (InvalidDataException ex)
        {
            _logger.LogInformation("A support photo was refused: {Reason}", ex.Message);
            input.Errors["Photos"] = _l["Support_PhotoRefused"];
            return View(nameof(New), await FormAsync(input));
        }
    }

    [Authorize]
    public async Task<IActionResult> Ticket(int id)
    {
        var ticket = await MineAsync(id);
        return ticket == null ? NotFound() : View(await ThreadAsync(ticket, guest: false));
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    [RequestSizeLimit(MaxUpload)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
    public async Task<IActionResult> Reply(int id, string? text, List<IFormFile>? photos)
    {
        var ticket = await MineAsync(id);
        if (ticket == null) return NotFound();

        var user = await _users.GetUserAsync(User);
        await AnswerAsync(ticket, NameOf(user), text, photos);
        return RedirectToAction(nameof(Ticket), new { id });
    }

    /// <summary>A guest's way in: the token is the key, so a wrong one looks exactly like a missing page.</summary>
    [HttpGet("Support/Guest/{token}")]
    public async Task<IActionResult> Guest(string token)
    {
        var ticket = await ByTokenAsync(token);
        return ticket == null ? NotFound() : View("GuestTicket", await ThreadAsync(ticket, guest: true));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("forms")]
    [RequestSizeLimit(MaxUpload)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUpload)]
    public async Task<IActionResult> GuestReply(string token, string? text, List<IFormFile>? photos)
    {
        var ticket = await ByTokenAsync(token);
        if (ticket == null) return NotFound();

        await AnswerAsync(ticket, ticket.GuestName ?? _l["Review_Customer"], text, photos);
        return RedirectToAction(nameof(Guest), new { token });
    }

    /// <summary>Photos stay outside wwwroot, so this check is the only way to one.</summary>
    public async Task<IActionResult> Photo(int id, string? token = null)
    {
        var attachment = await _unitOfWork.Repository<SupportAttachment>().FirstOrDefaultAsync(a => a.Id == id, a => a.Message!);
        if (attachment?.Message == null) return NotFound();

        var ticket = await _unitOfWork.Repository<SupportTicket>().GetByIdAsync(attachment.Message.TicketId);
        if (ticket == null) return NotFound();

        var allowed = StaffRoles.IsShopStaff(User)
            || (ticket.UserId != null && ticket.UserId == UserId)
            || (ticket.UserId == null && !string.IsNullOrEmpty(token) && CryptographicEquals(token, ticket.AccessToken));
        if (!allowed) return NotFound();

        var path = _support.PhotoPath(attachment.FileName);
        if (path == null) return NotFound();

        Response.Headers.CacheControl = "private, max-age=3600";
        return PhysicalFile(path, "image/jpeg");
    }

    private async Task AnswerAsync(SupportTicket ticket, string author, string? text, List<IFormFile>? photos)
    {
        var plain = ReviewText.ToPlain(text);
        if (plain.Length < 2 || plain.Length > SupportService.MaxTextLength)
        {
            TempData["ErrorMessage"] = _l["Support_TextHint"];
            return;
        }

        try
        {
            await _support.AddMessageAsync(ticket, fromStaff: false, author, plain, photos);
            await _notify.ToShopAsync(ticket, plain);
            TempData["SuccessMessage"] = _l["Support_Sent"];
        }
        catch (InvalidDataException ex)
        {
            _logger.LogInformation("A support photo was refused: {Reason}", ex.Message);
            TempData["ErrorMessage"] = _l["Support_PhotoRefused"];
        }
    }

    private async Task<SupportTicket?> MineAsync(int id)
    {
        var userId = UserId;
        return userId == null ? null : await _unitOfWork.Repository<SupportTicket>().FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId);
    }

    private async Task<SupportTicket?> ByTokenAsync(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length != 48) return null;
        var ticket = await _unitOfWork.Repository<SupportTicket>().FirstOrDefaultAsync(t => t.AccessToken == token);
        return ticket?.UserId == null ? ticket : null;
    }

    private async Task<SupportThreadViewModel> ThreadAsync(SupportTicket ticket, bool guest) => new()
    {
        Id = ticket.Id,
        Subject = ticket.Subject,
        Category = ticket.Category,
        Status = ticket.Status,
        Token = guest ? ticket.AccessToken : null,
        Messages = await _support.ThreadAsync(ticket.Id)
    };

    private async Task<SupportFormViewModel> FormAsync(SupportFormViewModel form)
    {
        var userId = UserId;
        form.Orders = (await _unitOfWork.Orders.FindAsync(o => o.UserId == userId))
            .OrderByDescending(o => o.CreatedAt)
            .Take(20)
            .Select(o => new SupportOrderOption(o.Id, o.OrderNumber))
            .ToList();
        return form;
    }

    private string NameOf(ApplicationUser? user)
    {
        var name = $"{user?.FirstName} {user?.LastName}".Trim();
        return name.Length > 0 ? name : _l["Review_Customer"];
    }

    private static bool CryptographicEquals(string a, string b) =>
        a.Length == b.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(a), System.Text.Encoding.UTF8.GetBytes(b));
}
