using System.Globalization;
using System.Security.Claims;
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
/// Newsletter: staff tell subscribers about a coupon (a sale like Black Friday), a new product, a new article, or write
/// their own message. One task per screen: choose → see the e-mail in both languages → Send. Nothing goes to everyone by
/// itself. Sending runs in the background (NewsletterWorker); this page shows how far it got.
/// </summary>
[Authorize(Roles = StaffRoles.Content)]
public class AdminNewsletterController : Controller
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly INewsletterService _newsletter;
    private readonly IPublicCouponService _coupons;
    private readonly IEmailService _email;
    private readonly ILocalizationService _l;
    private readonly IAutoTranslationService _translation;
    private readonly ShopLinks _links;
    private readonly IWebHostEnvironment _environment;
    private readonly UserManager<ApplicationUser> _users;
    private readonly ILogger<AdminNewsletterController> _logger;

    public AdminNewsletterController(IUnitOfWork unitOfWork, INewsletterService newsletter, IPublicCouponService coupons, IEmailService email,
        ILocalizationService l, IAutoTranslationService translation, ShopLinks links, IWebHostEnvironment environment,
        UserManager<ApplicationUser> users, ILogger<AdminNewsletterController> logger)
    {
        _unitOfWork = unitOfWork;
        _newsletter = newsletter;
        _coupons = coupons;
        _email = email;
        _l = l;
        _translation = translation;
        _links = links;
        _environment = environment;
        _users = users;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        var issues = await _unitOfWork.Repository<NewsletterIssue>().Query().AsNoTracking()
            .Where(i => i.Status != NewsletterIssueStatus.Draft || i.CreatedAt >= DateTime.UtcNow.AddDays(-30))
            .OrderByDescending(i => i.CreatedAt).Take(30)
            .Select(i => new AdminNewsletterRow(i.Id, i.Kind, i.Topic, i.TitlePl, i.Status, i.CreatedAt, i.QueuedAt, i.FinishedAt, i.Recipients, i.Sent, i.Failed))
            .ToListAsync();
        return View(new AdminNewsletterViewModel { Audience = await _newsletter.AudienceAsync(), Issues = issues });
    }

    // ---------- Write ----------

    /// <summary>
    /// The form. With an item chosen (<paramref name="id"/>) its words, address and photo are filled in from the shop;
    /// staff can change the words. <paramref name="issue"/> opens a draft again.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Compose(NewsletterKind kind = NewsletterKind.Coupon, int? id = null, int? issue = null)
    {
        var form = new AdminNewsletterForm { Kind = kind, ItemId = id };
        if (issue is int issueId)
        {
            var draft = await _unitOfWork.Repository<NewsletterIssue>().FirstOrDefaultAsync(i => i.Id == issueId && i.Status == NewsletterIssueStatus.Draft);
            if (draft == null) return RedirectToAction(nameof(Index));
            form = new AdminNewsletterForm
            {
                IssueId = draft.Id, Kind = draft.Kind, ItemId = draft.ItemId, Topic = draft.Topic,
                TitlePl = draft.TitlePl, TextPl = draft.TextPl, TitleEn = draft.TitleEn, TextEn = draft.TextEn, LinkTarget = TargetOf(draft)
            };
        }
        else if (id.HasValue)
        {
            var filled = await FillAsync(kind, id.Value);
            if (filled == null)
            {
                form.Errors["ItemId"] = _l["AdminNewsletter_ItemGone"];
                form.ItemId = null;
            }
            else
            {
                (form.TitlePl, form.TextPl, form.TitleEn, form.TextEn) = (filled.TitlePl, filled.TextPl, filled.TitleEn, filled.TextEn);
            }
        }
        await OptionsAsync(form);
        return View(form);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Compose(AdminNewsletterForm form)
    {
        form.Errors = new();
        form.TitlePl = form.TitlePl?.Trim();
        form.TextPl = form.TextPl?.Trim();

        NewsletterIssue? fromItem = null;
        if (form.Kind != NewsletterKind.Message)
        {
            fromItem = form.ItemId is int itemId ? await FillAsync(form.Kind, itemId) : null;
            if (fromItem == null) form.Errors["ItemId"] = _l["AdminNewsletter_ChooseItem"];
        }
        if (string.IsNullOrEmpty(form.TitlePl)) form.Errors["TitlePl"] = _l["AdminNewsletter_TitleRequired"];
        if (string.IsNullOrEmpty(form.TextPl)) form.Errors["TextPl"] = _l["AdminNewsletter_TextRequired"];

        if (form.Errors.Count > 0)
        {
            await OptionsAsync(form);
            return View(form);
        }

        // English the same way as the blog: typed, or translated, or the Polish words if the translator is away
        var english = new EnglishText(_translation, _logger);
        var titleEn = await english.FromAsync(form.TitleEn, form.TitlePl) ?? form.TitlePl!;
        var textEn = await english.FromAsync(form.TextEn, form.TextPl) ?? form.TextPl!;

        var issue = form.IssueId is int existing
            ? await _unitOfWork.Repository<NewsletterIssue>().FirstOrDefaultAsync(i => i.Id == existing && i.Status == NewsletterIssueStatus.Draft)
            : null;
        if (issue == null)
        {
            issue = new NewsletterIssue { CreatedAt = DateTime.UtcNow, CreatedBy = User.Identity?.Name };
            await _unitOfWork.Repository<NewsletterIssue>().AddAsync(issue);
        }

        issue.Kind = form.Kind;
        issue.ItemId = fromItem?.ItemId;
        issue.Topic = fromItem?.Topic ?? form.Topic;
        issue.TitlePl = Cut(form.TitlePl!, 200);
        issue.TextPl = Cut(form.TextPl!, 2000);
        issue.TitleEn = Cut(titleEn.Trim(), 200);
        issue.TextEn = Cut(textEn.Trim(), 2000);
        issue.LinkPl = fromItem?.LinkPl ?? MessageLink(form.LinkTarget, "pl");
        issue.LinkEn = fromItem?.LinkEn ?? MessageLink(form.LinkTarget, "en");
        issue.Image = fromItem?.Image;
        await _unitOfWork.SaveChangesAsync();

        if (english.Failed) TempData["NewsletterError"] = (string)_l["AdminNewsletter_NoTranslation"];
        return RedirectToAction(nameof(Preview), new { id = issue.Id });
    }

    // ---------- Look, then send ----------

    public async Task<IActionResult> Preview(int id)
    {
        var issue = await _unitOfWork.Repository<NewsletterIssue>().Query().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (issue == null) return NotFound();
        var audience = await _newsletter.AudienceAsync();
        return View(new AdminNewsletterPreviewViewModel
        {
            Id = issue.Id, Kind = issue.Kind, Topic = issue.Topic, Status = issue.Status, TitlePl = issue.TitlePl,
            Recipients = issue.Status == NewsletterIssueStatus.Draft ? audience.For(issue.Topic) : issue.Recipients,
            Sent = issue.Sent, Failed = issue.Failed, Me = (await _users.GetUserAsync(User))?.Email
        });
    }

    /// <summary>The e-mail itself, for the preview frame. The way-out link is a stand-in: it belongs to each subscriber.</summary>
    public async Task<IActionResult> Mail(int id, string lang = "pl")
    {
        var issue = await _unitOfWork.Repository<NewsletterIssue>().Query().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (issue == null) return NotFound();
        var html = await _newsletter.RenderAsync(issue, lang == "en" ? "en" : "pl", _links.Absolute("/Newsletter/Unsubscribe?token=preview"));
        return Content(html, "text/html; charset=utf-8");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Send(int id)
    {
        var issue = await _unitOfWork.Repository<NewsletterIssue>().FirstOrDefaultAsync(i => i.Id == id && i.Status == NewsletterIssueStatus.Draft);
        if (issue == null) return RedirectToAction(nameof(Index));

        var recipients = (await _newsletter.AudienceAsync()).For(issue.Topic);
        if (recipients == 0)
        {
            TempData["NewsletterError"] = (string)_l["AdminNewsletter_NobodyToSend"];
            return RedirectToAction(nameof(Preview), new { id });
        }

        issue.Status = NewsletterIssueStatus.Sending;
        issue.QueuedAt = DateTime.UtcNow;
        issue.Recipients = recipients;
        issue.CursorId = 0;
        await _unitOfWork.SaveChangesAsync();
        _logger.LogInformation("Newsletter issue {Id} released by {User} to {Recipients} subscribers", id, User.Identity?.Name, recipients);
        TempData["NewsletterNotice"] = string.Format(_l["AdminNewsletter_Sending"], recipients);
        return RedirectToAction(nameof(Index));
    }

    /// <summary>The same e-mail to the staff member's own address first, to see it in a real mailbox.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Test(int id, string? to)
    {
        var issue = await _unitOfWork.Repository<NewsletterIssue>().Query().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id);
        if (issue == null) return NotFound();
        var address = string.IsNullOrWhiteSpace(to) ? (await _users.GetUserAsync(User))?.Email : to.Trim();
        if (string.IsNullOrWhiteSpace(address) || !System.Net.Mail.MailAddress.TryCreate(address, out _))
        {
            TempData["NewsletterError"] = (string)_l["AdminEmailLog_TestNeedsAddress"];
            return RedirectToAction(nameof(Preview), new { id });
        }

        try
        {
            var html = await _newsletter.RenderAsync(issue, "pl", null);
            await _email.SendEmailAsync(address, issue.TitlePl, html, null, EmailKinds.Test);
            TempData["NewsletterNotice"] = string.Format(_l["AdminNewsletter_TestSent"], address);
        }
        catch (Exception ex)
        {
            TempData["NewsletterError"] = string.Format(_l["AdminEmailLog_TestFailed"], address, EmailKinds.Describe(ex));
        }
        return RedirectToAction(nameof(Preview), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var issue = await _unitOfWork.Repository<NewsletterIssue>().FirstOrDefaultAsync(i => i.Id == id && i.Status == NewsletterIssueStatus.Draft);
        if (issue != null)
        {
            _unitOfWork.Repository<NewsletterIssue>().Remove(issue);
            await _unitOfWork.SaveChangesAsync();
            TempData["NewsletterNotice"] = (string)_l["AdminNewsletter_Deleted"];
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Stops an announcement that is still going out; those who already got it keep it.</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Stop(int id)
    {
        var issue = await _unitOfWork.Repository<NewsletterIssue>().FirstOrDefaultAsync(i => i.Id == id && i.Status == NewsletterIssueStatus.Sending);
        if (issue != null)
        {
            issue.Status = NewsletterIssueStatus.Cancelled;
            issue.FinishedAt = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
            TempData["NewsletterNotice"] = string.Format(_l["AdminNewsletter_Stopped"], issue.Sent);
        }
        return RedirectToAction(nameof(Index));
    }

    // ---------- What an item says ----------

    // The item's words in both languages, its address and photo; null when it can't be announced (gone, hidden, private)
    private async Task<NewsletterIssue?> FillAsync(NewsletterKind kind, int id)
    {
        string T(string key, string lang) => _l.GetStringIn(key, NoticeMail.CultureOf(lang)) ?? key;

        switch (kind)
        {
            case NewsletterKind.Coupon:
            {
                var coupon = (await _coupons.GetPublicCouponsAsync()).FirstOrDefault(c => c.Id == id && c.CouponType == WishlistAlertRules.GeneralCoupon);
                if (coupon == null) return null;
                var value = coupon.DiscountType == "percentage" ? coupon.DiscountValue.ToString("0.##", CultureInfo.InvariantCulture) + "%" : null;
                string Title(string lang) => string.Format(T("AdminNewsletter_CouponTitle", lang),
                    value ?? NoticeMail.Money(coupon.DiscountValue, lang), coupon.Code);
                string Text(string lang) => (lang == "pl" && !string.IsNullOrWhiteSpace(coupon.Description) ? coupon.Description.Trim() + " " : string.Empty)
                    + NoticeMail.CouponLine(coupon, lang, key => T(key, lang)) + ".";

                var product = coupon.ProductId is int productId ? await ProductAsync(productId) : null;
                var category = coupon.CategoryId is int categoryId ? await _unitOfWork.Categories.GetByIdAsync(categoryId) : null;
                string Link(string lang) => product != null ? _links.Product(Slug(product, lang), lang)
                    : category != null ? _links.Category(category.Slug, lang)
                    : _links.Products(lang);
                return new NewsletterIssue
                {
                    ItemId = coupon.Id, Topic = NewsletterTopic.Discounts,
                    TitlePl = Title("pl"), TitleEn = Title("en"), TextPl = Text("pl"), TextEn = Text("en"),
                    LinkPl = Link("pl"), LinkEn = Link("en"), Image = product == null ? null : Photo(product)
                };
            }
            case NewsletterKind.Promotion:
            {
                // A running or planned promotion; one whose chosen products are all gone or hidden says nothing
                var promotion = await _unitOfWork.Repository<Promotion>().Query().AsNoTracking()
                    .Include(p => p.Category).ThenInclude(c => c!.Translations)
                    .Include(p => p.Products).ThenInclude(x => x.Product).ThenInclude(p => p.Translations)
                    .Include(p => p.Products).ThenInclude(x => x.Product).ThenInclude(p => p.Images)
                    .AsSplitQuery()
                    .FirstOrDefaultAsync(p => p.Id == id && p.EndsAt > DateTime.UtcNow);
                if (promotion == null) return null;
                var products = promotion.Products.Select(x => x.Product).Where(p => p.IsActive && !p.IsBusinessOnly).OrderBy(p => p.Name).ToList();
                if (promotion.Scope == PromotionScope.Products && products.Count == 0) return null;
                if (promotion.Scope == PromotionScope.Category && promotion.Category == null) return null;

                var first = DateOnly.FromDateTime(ShopClock.ToShopTime(promotion.StartsAt < DateTime.UtcNow ? DateTime.UtcNow : promotion.StartsAt));
                var last = PromotionRules.LastDay(promotion.EndsAt);
                string Day(DateOnly day, string lang) => day.ToDateTime(TimeOnly.MinValue).ToString("d MMMM", NoticeMail.CultureOf(lang));
                string Name(Product product, string lang) =>
                    product.Translations?.FirstOrDefault(t => t.CultureCode == (lang == "en" ? "en-US" : "pl-PL"))?.Name ?? product.Name;
                string What(string lang) => promotion.Scope switch
                {
                    PromotionScope.Shop => T("AdminNewsletter_PromotionShop", lang),
                    PromotionScope.Category => string.Format(T("AdminNewsletter_PromotionCategory", lang),
                        promotion.Category!.Translations?.FirstOrDefault(t => t.CultureCode == (lang == "en" ? "en-US" : "pl-PL"))?.Name ?? promotion.Category.Name),
                    _ => products.Count == 1 ? Name(products[0], lang) : T("AdminNewsletter_PromotionProducts", lang)
                };
                string Title(string lang) => string.Format(T("AdminNewsletter_PromotionTitle", lang), promotion.Percent, What(lang));
                string Text(string lang) => string.Format(T("AdminNewsletter_PromotionText", lang), Day(first, lang), Day(last, lang));
                // One product: its page; a category: the category; otherwise the Promocje page
                string Link(string lang) => promotion.Scope == PromotionScope.Products && products.Count == 1 ? _links.Product(Slug(products[0], lang), lang)
                    : promotion.Scope == PromotionScope.Category ? _links.Category(promotion.Category!.Slug, lang)
                    : _links.Sale(lang);
                return new NewsletterIssue
                {
                    ItemId = promotion.Id, Topic = NewsletterTopic.Discounts,
                    TitlePl = Title("pl"), TitleEn = Title("en"), TextPl = Text("pl"), TextEn = Text("en"),
                    LinkPl = Link("pl"), LinkEn = Link("en"),
                    Image = products.Select(Photo).FirstOrDefault(photo => photo != null)
                };
            }
            case NewsletterKind.Product:
            {
                var product = await ProductAsync(id);
                if (product == null || !product.IsActive || product.IsBusinessOnly) return null;
                string Name(string lang) => product.Translations?.FirstOrDefault(t => t.CultureCode == (lang == "en" ? "en-US" : "pl-PL"))?.Name ?? product.Name;
                string Text(string lang) => BlogText.Lead(null, product.Translations?.FirstOrDefault(t => t.CultureCode == (lang == "en" ? "en-US" : "pl-PL"))?.Description
                    ?? product.Description, 300);
                return new NewsletterIssue
                {
                    ItemId = product.Id, Topic = NewsletterTopic.Products,
                    TitlePl = Name("pl"), TitleEn = Name("en"), TextPl = Text("pl"), TextEn = Text("en"),
                    LinkPl = _links.Product(Slug(product, "pl"), "pl"), LinkEn = _links.Product(Slug(product, "en"), "en"), Image = Photo(product)
                };
            }
            case NewsletterKind.Article:
            {
                var blog = (await _unitOfWork.Blogs.GetPublishedBlogsAsync()).FirstOrDefault(b => b.Id == id);
                var pl = blog?.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL");
                if (blog == null || pl == null) return null;
                var en = blog.Translations!.FirstOrDefault(t => t.CultureCode == "en-US") ?? pl;
                return new NewsletterIssue
                {
                    ItemId = blog.Id, Topic = NewsletterTopic.Articles,
                    TitlePl = pl.Title, TitleEn = en.Title,
                    TextPl = BlogText.Lead(pl.Excerpt, pl.Content, 300), TextEn = BlogText.Lead(en.Excerpt, en.Content, 300),
                    LinkPl = _links.Article(pl.Slug, "pl"), LinkEn = _links.Article(en.Slug, "en"),
                    Image = WebImages.Existing(_environment, blog.FeaturedImage)
                };
            }
            default:
                return null;
        }
    }

    private Task<Product?> ProductAsync(int id) =>
        _unitOfWork.Products.Query().Include(p => p.Translations).Include(p => p.Images).FirstOrDefaultAsync(p => p.Id == id);

    private static string? Slug(Product product, string lang) =>
        product.Translations?.FirstOrDefault(t => t.CultureCode == (lang == "en" ? "en-US" : "pl-PL"))?.Slug ?? product.Slug;

    // The first photo that is really on the server; an e-mail can't show a missing file
    private string? Photo(Product product) => product.Images
        .OrderByDescending(i => i.IsPrimary).ThenBy(i => i.DisplayOrder)
        .Select(i => WebImages.Existing(_environment, i.ImageUrl))
        .FirstOrDefault(url => url != null && url.StartsWith('/'));

    // A message's button: the shop, a category or the blog
    private string MessageLink(string? target, string lang) => target switch
    {
        "blog" => _links.Blog(lang),
        "home" => "/" + lang,
        { } t when t.StartsWith("category:", StringComparison.Ordinal) => _links.Category(t["category:".Length..], lang),
        _ => _links.Products(lang)
    };

    private static string TargetOf(NewsletterIssue issue) =>
        issue.LinkPl.StartsWith("/pl/kategoria/", StringComparison.Ordinal) ? "category:" + Uri.UnescapeDataString(issue.LinkPl["/pl/kategoria/".Length..])
        : issue.LinkPl == "/pl/blog" ? "blog"
        : issue.LinkPl == "/pl" ? "home"
        : "products";

    private async Task OptionsAsync(AdminNewsletterForm form)
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" ? "en" : "pl";
        string T(string key) => _l.GetStringIn(key, NoticeMail.CultureOf(language)) ?? key;

        form.Coupons = (await _coupons.GetPublicCouponsAsync())
            .Where(c => c.CouponType == WishlistAlertRules.GeneralCoupon)
            .Select(c => new AdminCouponOption(c.Id.ToString(CultureInfo.InvariantCulture), $"{c.Code}: {NoticeMail.CouponLine(c, language, T)}"))
            .ToList();
        form.Articles = (await _unitOfWork.Blogs.GetPublishedBlogsAsync())
            .Select(b => new AdminCouponOption(b.Id.ToString(CultureInfo.InvariantCulture),
                b.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL")?.Title ?? $"#{b.Id}"))
            .Take(50)
            .ToList();
        var now = DateTime.UtcNow;
        form.Promotions = (await _unitOfWork.Repository<Promotion>().Query().AsNoTracking()
                .Where(p => p.EndsAt > now).OrderBy(p => p.StartsAt)
                .Select(p => new { p.Id, p.Name, p.Percent, p.StartsAt, p.EndsAt }).ToListAsync())
            .Select(p => new AdminCouponOption(p.Id.ToString(CultureInfo.InvariantCulture),
                $"{p.Name}: −{p.Percent} % ({ShopClock.ToShopTime(p.StartsAt):d MMM} – {PromotionRules.LastDay(p.EndsAt).ToDateTime(TimeOnly.MinValue):d MMM})"))
            .ToList();
        form.Categories = (await _unitOfWork.Categories.Query().AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync())
            .Select(c => new AdminCouponOption("category:" + c.Slug, c.Name))
            .ToList();
        if (form.Kind == NewsletterKind.Product && form.ItemId is int productId)
            form.ProductName = (await _unitOfWork.Products.GetByIdAsync(productId))?.Name;
        form.Audience = await _newsletter.AudienceAsync();
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}
