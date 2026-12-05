using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Kokomija.Data.Abstract;
using Kokomija.Models.ViewModels.Admin;
using Kokomija.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Kokomija.Controllers;

/// <summary>
/// The blog (admin roadmap 4.4): published, drafts and deleted, and one form. Staff write the Polish article; the web
/// address, the search description and (when left empty) the English text follow.
/// </summary>
[Authorize(Roles = StaffRoles.Content)]
public class AdminBlogController : Controller
{
    private readonly IBlogService _blogService;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IBlogImageService _blogImageService;
    private readonly ILocalizationService _l;
    private readonly ILogger<AdminBlogController> _logger;
    private readonly IConfiguration _configuration;
    private readonly IAutoTranslationService _translation;
    private readonly IWebHostEnvironment _environment;

    public AdminBlogController(IBlogService blogService, IUnitOfWork unitOfWork, IBlogImageService blogImageService,
        ILocalizationService localizationService, ILogger<AdminBlogController> logger, IConfiguration configuration,
        IAutoTranslationService translation, IWebHostEnvironment environment)
    {
        _blogService = blogService;
        _unitOfWork = unitOfWork;
        _blogImageService = blogImageService;
        _l = localizationService;
        _logger = logger;
        _configuration = configuration;
        _translation = translation;
        _environment = environment;
    }

    public async Task<IActionResult> Index(string tab = "published", string? q = null)
    {
        var culture = CultureInfo.CurrentUICulture.Name;
        var all = (await _blogService.GetAllAsync(includeDeleted: true)).ToList();

        var chosen = tab switch
        {
            "drafts" => all.Where(b => !b.IsDeleted && !b.IsPublished),
            "deleted" => all.Where(b => b.IsDeleted),
            _ => all.Where(b => !b.IsDeleted && b.IsPublished)
        };

        var query = q?.Trim();
        var rows = chosen.Select(b =>
            {
                var text = b.Translations?.FirstOrDefault(t => t.CultureCode == culture)
                    ?? b.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL")
                    ?? b.Translations?.FirstOrDefault();
                return new AdminBlogRow(b.Id, text?.Title ?? $"#{b.Id}", b.Category?.Name ?? string.Empty,
                    WebImages.Existing(_environment, b.FeaturedImage), b.IsPublished, b.Views, b.PublishedDate ?? b.UpdatedAt, text?.Slug);
            })
            .Where(r => string.IsNullOrEmpty(query) || r.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Date)
            .ToList();

        return View(new AdminBlogsViewModel
        {
            Tab = tab is "drafts" or "deleted" ? tab : "published",
            Query = query,
            Published = all.Count(b => !b.IsDeleted && b.IsPublished),
            Drafts = all.Count(b => !b.IsDeleted && !b.IsPublished),
            Deleted = all.Count(b => b.IsDeleted),
            Posts = rows
        });
    }

    public async Task<IActionResult> Create()
    {
        var model = new AdminBlogFormViewModel();
        await FillAsync(model);
        return View("Form", model);
    }

    /// <summary>The article as customers will see it, published or not. Only staff reach it, and search engines are told to skip it.</summary>
    [HttpGet]
    public async Task<IActionResult> Preview(int id, [FromServices] IBlogPageService pages)
    {
        var blog = await _blogService.GetByIdAsync(id);
        if (blog?.Translations == null || blog.Translations.Count == 0) return NotFound();

        return View("~/Views/Blog/Details.cshtml", pages.Preview(blog));
    }

    public async Task<IActionResult> Edit(int id)
    {
        var blog = await _blogService.GetByIdAsync(id);
        if (blog == null) return NotFound();

        var pl = blog.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL");
        var en = blog.Translations?.FirstOrDefault(t => t.CultureCode == "en-US");
        var model = new AdminBlogFormViewModel
        {
            Id = id,
            TitlePl = pl?.Title,
            ContentPl = pl?.Content,
            ExcerptPl = pl?.Excerpt,
            TitleEn = en?.Title,
            ContentEn = en?.Content,
            ExcerptEn = en?.Excerpt,
            TagsPl = pl?.Tags,
            TagsEn = en?.Tags,
            CategoryId = blog.CategoryId,
            ProductId = blog.ProductId,
            Publish = blog.IsPublished,
            IsLive = blog.IsPublished,
            PhotoUrl = WebImages.Existing(_environment, blog.FeaturedImage)
        };
        await FillAsync(model);
        return View("Form", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(30 * 1024 * 1024)]
    public async Task<IActionResult> Save(AdminBlogFormViewModel input, IFormFile? photo)
    {
        input.Errors = new();
        var blog = input.Id is int existingId ? await _blogService.GetByIdAsync(existingId) : null;
        if (input.Id != null && blog == null) return NotFound();

        var title = input.TitlePl?.Trim() ?? string.Empty;
        var content = input.ContentPl ?? string.Empty;
        if (title.Length == 0) input.Errors["TitlePl"] = _l["AdminBlog_TitleRequired"];
        if (PlainText(content).Length == 0) input.Errors["ContentPl"] = _l["AdminBlog_ContentRequired"];
        if (input.CategoryId == 0) input.Errors["CategoryId"] = _l["AdminBlog_CategoryRequired"];

        string? tempPhoto = null;
        if (photo is { Length: > 0 } && input.Errors.Count == 0)
        {
            var upload = await _blogImageService.UploadToTempAsync(photo);
            if (upload.Success) tempPhoto = upload.TempUrl;
            else input.Errors["Photo"] = PhotoMessages.Unreadable(_l, photo.FileName);
        }

        if (input.Errors.Count > 0)
        {
            input.IsLive = blog?.IsPublished == true;
            input.PhotoUrl = WebImages.Existing(_environment, blog?.FeaturedImage);
            await FillAsync(input);
            return View("Form", input);
        }

        var pl = blog?.Translations?.FirstOrDefault(t => t.CultureCode == "pl-PL");
        var en = blog?.Translations?.FirstOrDefault(t => t.CultureCode == "en-US");

        var excerpt = string.IsNullOrWhiteSpace(input.ExcerptPl) ? Shorten(PlainText(content), 200) : input.ExcerptPl.Trim();
        var english = new EnglishText(_translation, _logger);
        var titleEn = await english.FromAsync(input.TitleEn, title) ?? title;
        var excerptEn = await english.FromAsync(input.ExcerptEn, excerpt);
        var contentEn = PlainText(input.ContentEn).Length > 0 ? input.ContentEn! : await english.FromAsync(null, content) ?? content;
        var tags = Tags(input.TagsPl);
        var tagsEn = Tags(await english.FromAsync(input.TagsEn, tags));

        var translations = new List<BlogTranslationDto>
        {
            new()
            {
                CultureCode = "pl-PL",
                Title = title,
                Content = content,
                Excerpt = excerpt,
                // The web address stays once the article exists: links and search engines know it
                Slug = pl?.Slug ?? await UniqueSlugAsync(title, "pl-PL", input.Id),
                MetaDescription = pl?.MetaDescription is { Length: > 0 } metaPl && metaPl != pl.Excerpt ? metaPl : Shorten(excerpt, 160),
                MetaKeywords = pl?.MetaKeywords,
                Tags = tags
            },
            new()
            {
                CultureCode = "en-US",
                Title = titleEn,
                Content = contentEn,
                Excerpt = excerptEn,
                Slug = en?.Slug ?? await UniqueSlugAsync(titleEn, "en-US", input.Id),
                MetaDescription = en?.MetaDescription is { Length: > 0 } metaEn && metaEn != en.Excerpt ? metaEn : Shorten(excerptEn ?? titleEn, 160),
                MetaKeywords = en?.MetaKeywords,
                Tags = tagsEn
            }
        };

        var notice = english.Failed ? "AdminCategory_SavedNoTranslation" : "AdminBlog_Saved";
        var wasPublished = blog?.IsPublished == true;
        if (blog == null)
        {
            var created = await _blogService.CreateBlogAsync(new BlogCreateDto
            {
                CategoryId = input.CategoryId,
                ProductId = input.ProductId,
                IsPublished = input.Publish,
                FeaturedImage = tempPhoto,
                Translations = translations
            }, User.FindFirstValue(ClaimTypes.NameIdentifier)!);

            if (!created.Success) return await FailedAsync(input, created.Message);
            if (input.Publish && created.BlogId is int newId) TempData["NewsletterOfferId"] = newId;
        }
        else
        {
            var updated = await _blogService.UpdateBlogAsync(blog.Id, new BlogUpdateDto
            {
                Id = blog.Id,
                CategoryId = input.CategoryId,
                ProductId = input.ProductId,
                IsPublished = input.Publish,
                PublishedDate = blog.PublishedDate,
                AllowComments = blog.AllowComments,
                FeaturedImage = tempPhoto ?? blog.FeaturedImage,
                Translations = translations
            });

            if (!updated.Success) return await FailedAsync(input, updated.Message);
            if (input.Publish && !wasPublished) TempData["NewsletterOfferId"] = blog.Id;
        }

        TempData["BlogNotice"] = _l[notice];
        return RedirectToAction(nameof(Index), new { tab = input.Publish ? "published" : "drafts" });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Toggle(int id, string tab = "published")
    {
        var result = await _blogService.TogglePublishAsync(id);
        var blog = result.Success ? await _blogService.GetByIdAsync(id) : null;
        TempData["BlogNotice"] = _l[blog?.IsPublished == true ? "AdminBlog_PublishedDone" : "AdminBlog_UnpublishedDone"];
        if (blog?.IsPublished == true) TempData["NewsletterOfferId"] = blog.Id;
        return RedirectToAction(nameof(Index), new { tab });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, string tab = "published")
    {
        var result = await _blogService.DeleteBlogAsync(id);
        if (result.Success) TempData["BlogNotice"] = _l["AdminBlog_Deleted"];
        return RedirectToAction(nameof(Index), new { tab });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(int id)
    {
        var result = await _blogService.RestoreBlogAsync(id);
        if (result.Success) TempData["BlogNotice"] = _l["AdminBlog_Restored"];
        return RedirectToAction(nameof(Index), new { tab = "deleted" });
    }

    /// <summary>A picture dropped into the article (CKEditor posts it here with the anti-forgery header).</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [NotRecorded]   // changes nothing the team needs to see
    public async Task<IActionResult> UploadCKEditorImage(IFormFile upload)
    {
        if (upload == null || upload.Length == 0)
            return Json(new { uploaded = false, error = new { message = _l["AdminBlog_PhotoEmpty"].ToString() } });

        var result = await _blogImageService.UploadCKEditorImageAsync(upload);
        return result.Success
            ? Json(new { uploaded = true, url = result.PermanentUrl })
            : Json(new { uploaded = false, error = new { message = PhotoMessages.Unreadable(_l, upload.FileName) } });
    }

    // ---------- helpers ----------

    private async Task<IActionResult> FailedAsync(AdminBlogFormViewModel input, string reason)
    {
        _logger.LogWarning("An article could not be saved: {Reason}", reason);
        input.Errors["Form"] = _l["AdminBlog_SaveFailed"];
        await FillAsync(input);
        return View("Form", input);
    }

    // "moda, #Styl , moda" → "moda, Styl": each tag once, without the hash, within the column's 500 characters
    private static string? Tags(string? typed)
    {
        var tags = new List<string>();
        foreach (var tag in BlogText.Tags(typed))
        {
            if (string.Join(", ", tags.Append(tag)).Length > 500) break;
            tags.Add(tag.Length > 50 ? tag[..50].TrimEnd() : tag);
        }
        return tags.Count == 0 ? null : string.Join(", ", tags);
    }

    private static string PlainText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var text = Regex.Replace(html, "<[^>]+>", " ");
        return Regex.Replace(WebUtility.HtmlDecode(text), @"\s+", " ").Trim();
    }

    private static string Shorten(string text, int length)
    {
        if (text.Length <= length) return text;
        var cut = text.LastIndexOf(' ', length - 1);
        return text[..(cut > 0 ? cut : length)].TrimEnd() + "…";
    }

    private Task<string> UniqueSlugAsync(string title, string culture, int? blogId)
    {
        var slug = Slugs.From(title);
        return Slugs.UniqueAsync(string.IsNullOrEmpty(slug) ? "artykul" : slug, candidate => _blogService.SlugExistsAsync(candidate, culture, blogId));
    }

    private async Task FillAsync(AdminBlogFormViewModel model)
    {
        model.LicenseKey = _configuration["CKEditor:LicenseKey"];
        model.Categories = (await _unitOfWork.BlogCategories.GetActiveCategoriesAsync()).OrderBy(c => c.DisplayOrder)
            .Select(c => new AdminCouponOption(c.Id.ToString(CultureInfo.InvariantCulture), c.Name)).ToList();
        if (model.ProductId is int productId)
            model.ProductName = (await _unitOfWork.Products.GetByIdAsync(productId))?.Name;
    }
}
