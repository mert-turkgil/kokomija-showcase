using System.Net;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Stripe;

namespace Kokomija.Controllers;

/// <summary>
/// Zdarzenia Stripe (the developer only): the newest webhook events Stripe delivered (<see cref="StripeEvent"/>) and how
/// they ended. The record keeps 30 days and the page shows the newest <see cref="StripeEventRules.Shown"/>; Stripe's
/// Dashboard has the rest. "They say
/// they paid" starts here: the event is Processed and the order exists, or it Failed with the reason on it, or it never
/// arrived and the problem is on Stripe's side (the webhook destination). The one action, Run again, fetches a failed
/// event from Stripe by its id and runs it through the same <see cref="IStripeEventProcessor"/> as the webhook.
/// </summary>
[Authorize(Policy = StaffRoles.DeveloperPolicy)]
public class AdminStripeEventsController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IStripeEventProcessor _processor;
    private readonly ILocalizationService _l;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AdminStripeEventsController> _logger;

    public AdminStripeEventsController(IUnitOfWork unitOfWork, IStripeEventProcessor processor, ILocalizationService l,
        IConfiguration configuration, ILogger<AdminStripeEventsController> logger)
    {
        _unitOfWork = unitOfWork;
        _processor = processor;
        _l = l;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<IActionResult> Index(string? tab)
    {
        tab = tab is "failed" or "ignored" ? tab : "all";
        var rows = _unitOfWork.Repository<StripeEvent>().Query().AsNoTracking();
        var shown = tab switch
        {
            "failed" => rows.Where(e => e.Status == StripeEventStatus.Failed),
            "ignored" => rows.Where(e => e.Status == StripeEventStatus.Ignored),
            _ => rows
        };

        var model = new AdminStripeEventsViewModel
        {
            Tab = tab,
            All = await rows.CountAsync(),
            Failed = await rows.CountAsync(e => e.Status == StripeEventStatus.Failed),
            Ignored = await rows.CountAsync(e => e.Status == StripeEventStatus.Ignored),
            LiveKeys = (_configuration["Stripe:SecretKey"] ?? string.Empty).Contains("_live_", StringComparison.Ordinal)
        };
        var now = DateTime.UtcNow;
        model.Rows = (await shown.OrderByDescending(e => e.ReceivedAt)
                .Take(StripeEventRules.Shown).ToListAsync())
            .Select(e => new AdminStripeEventRow(e.EventId, e.Type, e.ObjectId, e.LiveMode, e.ReceivedAt, e.ProcessedAt, e.Status, e.Attempts,
                e.LastError, StripeEventRules.Decide(e.Status, e.LastAttemptAt, now) == StripeEventStart.Run))
            .ToList();
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rerun(string id, string? tab)
    {
        var row = await _unitOfWork.Repository<StripeEvent>().Query().AsNoTracking().FirstOrDefaultAsync(e => e.EventId == id);
        if (row == null)
            return NotFound();

        Event stripeEvent;
        try
        {
            stripeEvent = await new EventService().GetAsync(id);
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe event {EventId} could not be fetched for a re-run", id);
            Say(false, ex.HttpStatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                ? _l["AdminStripeEvents_NoPermission"]
                : ex.HttpStatusCode == HttpStatusCode.NotFound
                    ? string.Format(_l["AdminStripeEvents_Gone"], id)
                    : string.Format(_l["AdminStripeEvents_FetchFailed"], ex.Message));
            return RedirectToAction(nameof(Index), new { tab });
        }

        // The hash stays the original delivery's: this is the same event
        var result = await _processor.ProcessAsync(stripeEvent, row.PayloadHash);
        Say(result.Outcome is StripeEventOutcome.Processed or StripeEventOutcome.Ignored, result.Outcome switch
        {
            StripeEventOutcome.Processed => string.Format(_l["AdminStripeEvents_Processed"], id),
            StripeEventOutcome.Ignored => string.Format(_l["AdminStripeEvents_Ignored"], id),
            StripeEventOutcome.AlreadyDone => string.Format(_l["AdminStripeEvents_AlreadyDone"], id),
            StripeEventOutcome.InProgress => string.Format(_l["AdminStripeEvents_InProgress"], id),
            _ => string.Format(_l["AdminStripeEvents_Failed"], id, result.Error)
        });
        return RedirectToAction(nameof(Index), new { tab });
    }

    private void Say(bool ok, string message) => TempData[ok ? "StripeEventsNotice" : "StripeEventsError"] = message;
}
