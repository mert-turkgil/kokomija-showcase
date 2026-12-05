using System.Globalization;
using System.Security.Claims;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// "Add a product" as six short steps (admin roadmap 4.2): photos, name and description, packs and prices,
/// sizes and colours, stock, then a preview with Publish. Every step is saved in the database (ProductDraftService),
/// so staff can stop and continue later from any computer; nothing reaches the shop or Stripe before Publish.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
[Route("AdminProduct/New")]
public class AdminNewProductController : Controller
{
    private readonly IProductDraftService _drafts;
    private readonly ILocalizationService _l;

    public AdminNewProductController(IProductDraftService drafts, ILocalizationService localizer)
    {
        _drafts = drafts;
        _l = localizer;
    }

    // GET /AdminProduct/New: unfinished products and the button to start a new one
    [HttpGet("")]
    public async Task<IActionResult> Index() => View(await _drafts.ListAsync());

    [HttpPost("Start")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start()
    {
        var draft = await _drafts.CreateAsync(User.FindFirstValue(ClaimTypes.NameIdentifier), User.Identity?.Name);
        return RedirectToAction(nameof(Step), new { id = draft.Id, step = 1 });
    }

    [HttpGet("{id:int}/{step:int}")]
    public async Task<IActionResult> Step(int id, int step)
    {
        var found = await _drafts.GetAsync(id);
        if (found == null) return DraftGone();
        var (draft, data) = found.Value;

        // Steps not reached yet open at the furthest one the person got to
        if (step < 1 || step > draft.Step)
            return RedirectToAction(nameof(Step), new { id, step = draft.Step });

        return await StepView(draft.Id, step, draft.Step, data, draft.UpdatedAt, new(), TempData["DraftNotice"] as string);
    }

    /// <summary>
    /// Saves one step. go = next (checked, then the next step), back (saved without checks), save (saved, back to
    /// the drafts list), autosave (script, no checks, JSON answer) or a photo action on step 1.
    /// </summary>
    [HttpPost("{id:int}/{step:int}")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(200 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 200 * 1024 * 1024)]
    [NotRecorded]   // a step of the draft; publishing it is recorded
    public async Task<IActionResult> Step(int id, int step, string? go, string? photo)
    {
        var found = await _drafts.GetAsync(id);
        if (found == null) return go == "autosave" ? NotFound() : DraftGone();
        var (draft, data) = found.Value;
        step = Math.Clamp(step, 1, ProductDraftStepViewModel.StepCount);

        Apply(step, data);

        var problems = new List<string>();
        if (step == 1)
        {
            if (Request.Form.Files.Count > 0)
                problems = await _drafts.AddPhotosAsync(draft, data, Request.Form.Files);
            if (go == "remove" && photo != null) _drafts.RemovePhoto(draft, data, photo);
            if (go is "left" or "right" && photo != null) _drafts.MovePhoto(data, photo, go == "left" ? -1 : 1);
        }

        if (go == "autosave")
        {
            await _drafts.SaveAsync(draft, data, step);
            return Json(new { ok = true, problems, photos = data.Photos, savedAt = DateTime.UtcNow });
        }

        if (go is "upload" or "remove" or "left" or "right")
        {
            await _drafts.SaveAsync(draft, data, step);
            if (problems.Count > 0) TempData["DraftNotice"] = string.Join(" ", problems);
            return RedirectToAction(nameof(Step), new { id, step });
        }

        if (go == "back")
        {
            await _drafts.SaveAsync(draft, data, step);
            return RedirectToAction(nameof(Step), new { id, step = Math.Max(1, step - 1) });
        }

        if (go == "save")
        {
            await _drafts.SaveAsync(draft, data, step);
            TempData["DraftsNotice"] = _l["Draft_SavedForLater"];
            return RedirectToAction(nameof(Index));
        }

        // Next: the step must be right before moving on; its errors appear next to the fields
        var errors = await _drafts.ValidateAsync(data, step);
        await _drafts.SaveAsync(draft, data, errors.Count == 0 ? step + 1 : step);
        if (errors.Count > 0 || problems.Count > 0)
            return await StepView(draft.Id, step, draft.Step, data, draft.UpdatedAt, errors, problems.Count > 0 ? string.Join(" ", problems) : null);

        return RedirectToAction(nameof(Step), new { id, step = Math.Min(step + 1, ProductDraftStepViewModel.StepCount) });
    }

    [HttpPost("{id:int}/Publish")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Publish(int id)
    {
        var found = await _drafts.GetAsync(id);
        if (found == null) return DraftGone();
        var (draft, data) = found.Value;

        var result = await _drafts.PublishAsync(draft, data, $"{Request.Scheme}://{Request.Host}");
        if (result.Success)
        {
            TempData["PublishedIds"] = string.Join(",", result.Created.Select(c => c.ProductId));
            TempData["PublishedTranslationFailed"] = result.TranslationFailed;
            return RedirectToAction(nameof(Published));
        }

        // Something is missing: open the first step with a problem; or stay on the preview with the error
        if (result.Errors.Count > 0)
        {
            var firstStep = result.Errors.Keys.Select(StepOfField).Min();
            return await StepView(draft.Id, firstStep, draft.Step, data, draft.UpdatedAt, result.Errors, _l["Draft_FixBeforePublish"]);
        }
        var notice = result.Created.Count > 0
            ? string.Format(_l["Draft_PartlyPublished"], string.Join(", ", result.Created.Select(c => c.Name))) + " " + result.Error
            : result.Error;
        return await StepView(draft.Id, ProductDraftStepViewModel.StepCount, draft.Step, data, draft.UpdatedAt, new(), notice);
    }

    [HttpGet("Published")]
    public async Task<IActionResult> Published([FromServices] Kokomija.Data.Abstract.IUnitOfWork unitOfWork)
    {
        var ids = (TempData["PublishedIds"] as string ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        if (ids.Count == 0) return RedirectToAction("Index", "AdminProduct");
        var products = (await unitOfWork.Products.FindAsync(p => ids.Contains(p.Id), p => p.Images)).OrderBy(p => p.PackSize).ToList();
        ViewBag.TranslationFailed = TempData["PublishedTranslationFailed"] as bool? == true;
        return View(products);
    }

    [HttpPost("{id:int}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var found = await _drafts.GetAsync(id);
        if (found != null)
        {
            await _drafts.DeleteAsync(found.Value.Draft);
            TempData["DraftsNotice"] = _l["Draft_Deleted"];
        }
        return RedirectToAction(nameof(Index));
    }

    // ---------- helpers ----------

    private IActionResult DraftGone()
    {
        TempData["DraftsNotice"] = _l["Draft_NotFound"];
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> StepView(int id, int step, int reached, ProductDraftData data, DateTime updatedAt,
        Dictionary<string, string> errors, string? notice)
    {
        var model = new ProductDraftStepViewModel
        {
            DraftId = id,
            Step = step,
            ReachedStep = Math.Max(reached, step),
            Data = data,
            UpdatedAt = updatedAt,
            Errors = errors,
            Notice = notice
        };
        await _drafts.FillOptionsAsync(model);
        return View("Step", model);
    }

    private static int StepOfField(string field) => field switch
    {
        "NamePl" or "DescriptionPl" or "CategoryId" => 2,
        "Packs" or "MinBusinessQuantity" => 3,
        _ when field.StartsWith("Price_") || field.StartsWith("BusinessPrice_") => 3,
        "SizeIds" or "ColorIds" => 4,
        "Stock" => 5,
        _ => ProductDraftStepViewModel.StepCount
    };

    /// <summary>Copies the posted fields of one step into the draft (no checks: those run on "next").</summary>
    private void Apply(int step, ProductDraftData data)
    {
        var form = Request.Form;
        string? Text(string key) => form.TryGetValue(key, out var v) ? v.ToString() : null;
        bool Has(string key) => form.ContainsKey(key);

        switch (step)
        {
            case 2:
                if (Has("NamePl")) data.NamePl = Text("NamePl")?.Trim();
                if (Has("DescriptionPl")) data.DescriptionPl = Text("DescriptionPl")?.Trim();
                if (Has("NameEn")) data.NameEn = Text("NameEn")?.Trim();
                if (Has("DescriptionEn")) data.DescriptionEn = Text("DescriptionEn")?.Trim();
                if (Has("CategoryId")) data.CategoryId = int.TryParse(Text("CategoryId"), out var c) && c > 0 ? c : null;
                break;

            case 3:
                if (!Has("PacksPosted")) break;
                var chosen = form["Pack"].Select(v => int.TryParse(v, out var q) ? q : 0).Where(q => q > 0).Distinct().ToList();
                data.Packs = chosen.Select(q => new DraftPack
                {
                    Quantity = q,
                    Price = Money(Text($"Price_{q}")),
                    BusinessPrice = Money(Text($"BusinessPrice_{q}"))
                }).OrderBy(p => p.Quantity).ToList();
                data.ForBusiness = form["ForBusiness"].Contains("true");
                data.BusinessOnly = data.ForBusiness && form["BusinessOnly"].Contains("true");
                data.MinBusinessQuantity = int.TryParse(Text("MinBusinessQuantity"), out var m) ? m : 0;
                break;

            case 4:
                if (!Has("ChoicesPosted")) break;
                data.SizeIds = form["SizeIds"].Select(v => int.TryParse(v, out var s) ? s : 0).Where(s => s > 0).Distinct().ToList();
                data.ColorIds = form["ColorIds"].Select(v => int.TryParse(v, out var s) ? s : 0).Where(s => s > 0).Distinct().ToList();
                break;

            case 5:
                foreach (var key in form.Keys.Where(k => k.StartsWith("Stock_")))
                {
                    var parts = key.Split('_');
                    if (parts.Length != 4 || !int.TryParse(parts[1], out var pack) || !int.TryParse(parts[2], out var size) || !int.TryParse(parts[3], out var colour))
                        continue;
                    data.Stock[ProductDraftData.StockKey(pack, size, colour)] = int.TryParse(Text(key), out var n) ? n : 0;
                }
                break;
        }
    }

    // "9,95", "9.95" and "9" are all prices; anything else is no price
    private static decimal? Money(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalised = text.Trim().Replace(" ", "").Replace("zł", "", StringComparison.OrdinalIgnoreCase).Replace(',', '.');
        return decimal.TryParse(normalised, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? Math.Round(value, 2, MidpointRounding.AwayFromZero)
            : null;
    }
}
