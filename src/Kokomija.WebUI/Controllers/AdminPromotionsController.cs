using System.Globalization;
using Kokomija.Data.Abstract;
using Kokomija.Entity;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Kokomija.Controllers;

/// <summary>
/// Promocje (roadmap 8.4 step 5): a percent off chosen products, a category with its subcategories, or the whole shop, between two
/// days. No price is rewritten: the shop reads the sale price through PromotionRules, so prices go back by themselves when it ends.
/// A planned promotion can change or go; a running one keeps its percent, what it covers and its start (its 30-day lowest price
/// depends on them), and can be made longer, shorter or ended now; an ended one stays as a record.
/// </summary>
[Authorize(Roles = StaffRoles.Shop)]
public class AdminPromotionsController : Controller
{
    /// <summary>More than this many chosen products is a category's job.</summary>
    public const int MostProducts = 300;

    private static readonly TimeSpan ListEndedFor = TimeSpan.FromDays(90);

    private readonly IUnitOfWork _unitOfWork;
    private readonly ILocalizationService _l;

    public AdminPromotionsController(IUnitOfWork unitOfWork, ILocalizationService localizer)
    {
        _unitOfWork = unitOfWork;
        _l = localizer;
    }

    private IQueryable<Promotion> Promotions => _unitOfWork.Repository<Promotion>().Query();

    public async Task<IActionResult> Index()
    {
        var now = DateTime.UtcNow;
        var since = now - ListEndedFor;
        var rows = await Promotions.AsNoTracking()
            .Where(p => p.EndsAt > since)
            .OrderBy(p => p.StartsAt).ThenBy(p => p.Id)
            .Select(p => new
            {
                p.Id, p.Name, p.Percent, p.Scope, p.StartsAt, p.EndsAt, p.EndedEarlyAt,
                Category = p.Category != null ? p.Category.Name : null,
                Count = p.Products.Count,
                Names = p.Products.OrderBy(x => x.Product.Name).Select(x => x.Product.Name).Take(3).ToList()
            })
            .ToListAsync();

        var model = new AdminPromotionsViewModel();
        foreach (var p in rows)
        {
            var row = new AdminPromotionRow(p.Id, p.Name, p.Percent, What(p.Scope, p.Category, p.Count, p.Names),
                DateOnly.FromDateTime(ShopClock.ToShopTime(p.StartsAt)), PromotionRules.LastDay(p.EndsAt), p.EndedEarlyAt != null);
            switch (PromotionRules.State(p.StartsAt, p.EndsAt, now))
            {
                case PromotionState.Running: model.Running.Add(row); break;
                case PromotionState.Planned: model.Planned.Add(row); break;
                default: model.Ended.Add(row); break;
            }
        }
        model.Ended.Reverse();   // the latest first
        return View(model);
    }

    public async Task<IActionResult> Create()
    {
        var today = DateOnly.FromDateTime(ShopClock.Now());
        var model = new AdminPromotionFormViewModel { From = today, Until = today.AddDays(6) };
        await FillAsync(model);
        return View("Form", model);
    }

    public async Task<IActionResult> Edit(int id)
    {
        var promotion = await Promotions.AsNoTracking().Include(p => p.Products).FirstOrDefaultAsync(p => p.Id == id);
        if (promotion == null) return NotFound();
        var state = PromotionRules.State(promotion.StartsAt, promotion.EndsAt, DateTime.UtcNow);
        if (state == PromotionState.Ended)
        {
            TempData["PromotionsNotice"] = _l["AdminPromo_EndedFixed"];
            return RedirectToAction(nameof(Index));
        }

        var model = new AdminPromotionFormViewModel
        {
            Id = promotion.Id,
            Name = promotion.Name,
            Percent = promotion.Percent,
            Scope = ScopeName(promotion.Scope),
            CategoryId = promotion.CategoryId,
            ProductIds = promotion.Products.Select(p => p.ProductId).ToList(),
            From = DateOnly.FromDateTime(ShopClock.ToShopTime(promotion.StartsAt)),
            Until = PromotionRules.LastDay(promotion.EndsAt),
            State = state == PromotionState.Running ? "running" : "planned",
        };
        await FillAsync(model);
        return View("Form", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(AdminPromotionFormViewModel input)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(ShopClock.Now(now));
        Promotion? promotion = null;
        if (input.Id is int id)
        {
            promotion = await Promotions.Include(p => p.Products).FirstOrDefaultAsync(p => p.Id == id);
            if (promotion == null) return NotFound();
        }
        var state = promotion == null ? PromotionState.Planned : PromotionRules.State(promotion.StartsAt, promotion.EndsAt, now);
        if (state == PromotionState.Ended)
        {
            TempData["PromotionsNotice"] = _l["AdminPromo_EndedFixed"];
            return RedirectToAction(nameof(Index));
        }
        var running = state == PromotionState.Running;
        if (running)
        {
            // What can't change once it runs comes from the record, whatever the form sent
            input.Percent = promotion!.Percent;
            input.Scope = ScopeName(promotion.Scope);
            input.CategoryId = promotion.CategoryId;
            input.ProductIds = promotion.Products.Select(p => p.ProductId).ToList();
            input.From = DateOnly.FromDateTime(ShopClock.ToShopTime(promotion.StartsAt));
            input.State = "running";
        }

        var errors = input.Errors;
        input.Name = (input.Name ?? string.Empty).Trim();
        if (input.Name.Length == 0) errors["Name"] = _l["AdminPromo_NameRequired"];
        else if (input.Name.Length > 120) errors["Name"] = _l["AdminPromo_NameTooLong"];

        if (input.Percent is not (>= PromotionRules.MinPercent and <= PromotionRules.MaxPercent))
            errors["Percent"] = string.Format(_l["AdminPromo_PercentRange"], PromotionRules.MinPercent, PromotionRules.MaxPercent);

        var scope = input.Scope switch { "category" => PromotionScope.Category, "shop" => PromotionScope.Shop, _ => PromotionScope.Products };
        input.Scope = ScopeName(scope);
        var productIds = input.ProductIds.Where(i => i > 0).Distinct().ToList();
        if (scope == PromotionScope.Products && !running)
        {
            productIds = await _unitOfWork.Products.Query().Where(p => productIds.Contains(p.Id)).Select(p => p.Id).ToListAsync();
            if (productIds.Count == 0) errors["ProductIds"] = _l["AdminPromo_PickProducts"];
            else if (productIds.Count > MostProducts) errors["ProductIds"] = string.Format(_l["AdminPromo_TooManyProducts"], MostProducts);
        }
        input.ProductIds = productIds;
        if (scope == PromotionScope.Category && !running
            && (input.CategoryId is not int categoryId || !await _unitOfWork.Categories.AnyAsync(c => c.Id == categoryId && !c.IsDeleted)))
            errors["CategoryId"] = _l["AdminPromo_PickCategory"];

        if (input.From == null) errors["From"] = _l["AdminPromo_FromRequired"];
        else if (!running && input.From < today) errors["From"] = _l["AdminPromo_FromPast"];
        if (input.Until == null) errors["Until"] = _l["AdminPromo_UntilRequired"];
        else if (input.Until < today) errors["Until"] = _l["AdminPromo_UntilPast"];
        else if (input.From != null && input.Until < input.From) errors["Until"] = _l["AdminPromo_UntilBeforeFrom"];
        else if (input.From != null && input.Until.Value.DayNumber - input.From.Value.DayNumber + 1 > PromotionRules.LongestDays)
            errors["Until"] = string.Format(_l["AdminPromo_TooLong"], PromotionRules.LongestDays);

        if (errors.Count > 0)
        {
            await FillAsync(input);
            return View("Form", input);
        }

        var (startsAt, endsAt) = PromotionRules.Period(input.From!.Value, input.Until!.Value);
        if (running)
        {
            promotion!.Name = input.Name;
            // Shorter or longer; ending today stops it at midnight
            promotion.EndsAt = endsAt;
        }
        else
        {
            // Starting today means from now: a sale never begins in the past
            if (startsAt < now) startsAt = now;
            promotion ??= new Promotion { CreatedAt = now, CreatedBy = User.Identity?.Name };
            promotion.Name = input.Name;
            promotion.Percent = input.Percent!.Value;
            promotion.Scope = scope;
            promotion.CategoryId = scope == PromotionScope.Category ? input.CategoryId : null;
            promotion.StartsAt = startsAt;
            promotion.EndsAt = endsAt;
            var keep = scope == PromotionScope.Products ? productIds.ToHashSet() : new HashSet<int>();
            foreach (var gone in promotion.Products.Where(p => !keep.Contains(p.ProductId)).ToList())
                promotion.Products.Remove(gone);
            foreach (var added in keep.Except(promotion.Products.Select(p => p.ProductId)))
                promotion.Products.Add(new PromotionProduct { ProductId = added });
            if (promotion.Id == 0) await _unitOfWork.Repository<Promotion>().AddAsync(promotion);
        }
        await _unitOfWork.SaveChangesAsync();

        TempData["PromotionsNotice"] = string.Format(_l[input.Id == null ? "AdminPromo_Added" : "AdminPromo_Saved"], promotion.Name);
        // A new promotion: offer to tell the newsletter's subscribers (nothing goes out until staff press Send there)
        if (input.Id == null) TempData["NewsletterOfferId"] = promotion.Id;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>"Zakończ teraz": a running promotion stops this moment; prices are the regular ones again at once.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> End(int id)
    {
        var promotion = await Promotions.FirstOrDefaultAsync(p => p.Id == id);
        if (promotion == null) return NotFound();
        var now = DateTime.UtcNow;
        if (PromotionRules.State(promotion.StartsAt, promotion.EndsAt, now) == PromotionState.Running)
        {
            promotion.EndsAt = now;
            promotion.EndedEarlyAt = now;
            await _unitOfWork.SaveChangesAsync();
            TempData["PromotionsNotice"] = string.Format(_l["AdminPromo_EndedNow"], promotion.Name);
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>A planned promotion that never ran can go; one that ran stays as the record of its prices.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var promotion = await Promotions.Include(p => p.Products).FirstOrDefaultAsync(p => p.Id == id);
        if (promotion == null) return NotFound();
        if (PromotionRules.State(promotion.StartsAt, promotion.EndsAt, DateTime.UtcNow) == PromotionState.Planned)
        {
            _unitOfWork.Repository<Promotion>().Remove(promotion);
            await _unitOfWork.SaveChangesAsync();
            TempData["PromotionsNotice"] = string.Format(_l["AdminPromo_Deleted"], promotion.Name);
        }
        return RedirectToAction(nameof(Index));
    }

    // ---------- Helpers ----------

    private static string ScopeName(PromotionScope scope) => scope switch
    {
        PromotionScope.Category => "category",
        PromotionScope.Shop => "shop",
        _ => "products"
    };

    private string What(PromotionScope scope, string? category, int count, IReadOnlyList<string> names) => scope switch
    {
        PromotionScope.Shop => _l["AdminPromo_WhatShop"],
        PromotionScope.Category => category == null ? _l["AdminPromo_WhatNoCategory"] : string.Format(_l["AdminPromo_WhatCategory"], category),
        _ => string.Format(_l[Plurals.Key("AdminPromo_WhatProducts", count, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)], count)
             + (names.Count > 0 ? ": " + string.Join(", ", names) + (count > names.Count ? "…" : string.Empty) : string.Empty)
    };

    private async Task FillAsync(AdminPromotionFormViewModel model)
    {
        // Categories as a tree: each under its parent, indented
        var categories = (await _unitOfWork.Categories.FindAsync(c => !c.IsDeleted)).ToList();
        var options = new List<AdminPromotionCategory>();
        void Add(int? parent, int depth)
        {
            foreach (var c in categories.Where(c => c.ParentCategoryId == parent).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name))
            {
                options.Add(new AdminPromotionCategory(c.Id, new string(' ', depth) + c.Name, c.Name));
                if (depth < 6) Add(c.Id, depth + 1);
            }
        }
        Add(null, 0);
        model.Categories = options;
        model.CategoryName = options.FirstOrDefault(o => o.Id == model.CategoryId)?.Name;

        model.Products = model.ProductIds.Count == 0 ? new()
            : await _unitOfWork.Products.Query().AsNoTracking()
                .Where(p => model.ProductIds.Contains(p.Id))
                .OrderBy(p => p.Name)
                .Select(p => new AdminPromotionProduct(p.Id, p.Name, p.Price))
                .ToListAsync();
    }
}
