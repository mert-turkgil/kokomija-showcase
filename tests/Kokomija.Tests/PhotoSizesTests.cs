using Kokomija.Services;
using Kokomija.TagHelpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace Kokomija.Tests;

/// <summary>
/// The WebP sizes pages choose from (PhotoSizes), the catalog that remembers them (PhotoCatalog) and the tag that writes them
/// (PhotoTagHelper): the right widths, never enlarged, the shape kept, transparency kept, stale or orphaned copies noticed, and
/// nothing read from outside wwwroot.
/// </summary>
public sealed class PhotoSizesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "kk-photos-" + Guid.NewGuid().ToString("N"));
    private readonly string _web;

    public PhotoSizesTests()
    {
        _web = Path.Combine(_root, "wwwroot");
        Directory.CreateDirectory(Path.Combine(_web, "img", "Products", "7"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(1600, new[] { 320, 640, 960, 1280, 1600 })]
    [InlineData(800, new[] { 320, 640, 800 })]
    [InlineData(2400, new[] { 320, 640, 960, 1280, 1600, 1920 })]
    [InlineData(1920, new[] { 320, 640, 960, 1280, 1600, 1920 })]
    [InlineData(300, new[] { 300 })]
    [InlineData(0, new int[0])]
    public void Widths_never_go_past_the_original(int original, int[] expected) =>
        Assert.Equal(expected, PhotoSizes.WidthsFor(original));

    [Fact]
    public void A_size_is_named_after_its_photo_and_read_back()
    {
        Assert.Equal("/img/Products/7/a1b2.w640.webp", PhotoSizes.SizePath("/img/Products/7/a1b2.jpg", 640));
        Assert.True(PhotoSizes.TryParse("a1b2.w640.webp", out var stem, out var width));
        Assert.Equal(("a1b2", 640), (stem, width));
        Assert.False(PhotoSizes.TryParse("a1b2.webp", out _, out _));
        Assert.False(PhotoSizes.TryParse("a1b2.w640.jpg", out _, out _));
    }

    [Theory]
    [InlineData("Products/7/a.jpg", true)]
    [InlineData("categories/a.PNG", true)]
    [InlineData("Carousel/1.jpeg", true)]
    [InlineData("logo_black.png", false)]                 // the site's own pictures at the top of img/
    [InlineData("brand/kokomija-logo.png", false)]
    [InlineData("Products/drafts/3/a.jpg", false)]        // not published yet
    [InlineData("Blog/Temp/a.jpg", false)]
    [InlineData("Carousel/temp/a.jpg", false)]
    [InlineData("Products/7/a.w640.webp", false)]          // a size itself
    [InlineData("Products/7/notes.txt", false)]
    public void Only_photos_in_photo_folders_get_sizes(string path, bool wanted) =>
        Assert.Equal(wanted, PhotoSizes.Wanted(path));

    [Fact]
    public void Making_sizes_keeps_the_shape_and_notices_a_replaced_photo()
    {
        var photo = Photo("a.jpg", 1000, 1250);

        Assert.Equal([320, 640, 960, 1000], PhotoSizes.Make(photo));
        foreach (var width in new[] { 320, 640, 960, 1000 })
        {
            using var codec = SKCodec.Create(PhotoSizes.SizePath(photo, width));
            Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
            Assert.Equal(width, codec.Info.Width);
            Assert.Equal((int)Math.Round(width * 1.25), codec.Info.Height);
        }
        Assert.True(PhotoSizes.Current(photo, 1000));

        // The same name, a new picture: its copies are out of date
        File.SetLastWriteTimeUtc(photo, DateTime.UtcNow.AddMinutes(5));
        Assert.False(PhotoSizes.Current(photo, 1000));
    }

    [Fact]
    public void A_transparent_png_stays_transparent()
    {
        var path = Path.Combine(_web, "img", "Products", "7", "cut.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(400, 400, SKColorType.Rgba8888, SKAlphaType.Premul)))
        {
            bitmap.Erase(SKColors.Transparent);
            using var canvas = new SKCanvas(bitmap);
            canvas.DrawRect(100, 100, 200, 200, new SKPaint { Color = SKColors.Red });
            using var data = SKImage.FromBitmap(bitmap).Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        PhotoSizes.Make(path);

        using var size = SKBitmap.Decode(PhotoSizes.SizePath(path, 320));
        Assert.Equal(0, size.GetPixel(5, 5).Alpha);
        Assert.Equal(255, size.GetPixel(160, 160).Alpha);
    }

    [Fact]
    public void Copies_whose_photo_is_gone_are_found()
    {
        var folder = Path.Combine(_web, "img", "Products", "7");
        var kept = Photo("kept.jpg", 400, 500);
        PhotoSizes.Make(kept);
        File.WriteAllBytes(Path.Combine(folder, "gone.w320.webp"), [1]);
        File.WriteAllBytes(Path.Combine(folder, "original.webp"), [1]);   // not a size: left alone

        Assert.Equal([Path.Combine(folder, "gone.w320.webp")], PhotoSizes.Orphans(folder).ToList());
    }

    [Fact]
    public void The_catalog_reads_a_photo_once_queues_its_sizes_and_offers_them_when_made()
    {
        var photo = Photo("a.jpg", 1000, 1250);
        var catalog = Catalog();

        var before = catalog.Find("img/Products/7/a.jpg");
        Assert.NotNull(before);
        Assert.Equal((1000, 1250), (before.Width, before.Height));
        Assert.StartsWith("/img/Products/7/a.jpg?v=", before.Url);
        Assert.Empty(before.Sizes);
        Assert.Null(before.SrcSet);
        Assert.True(catalog.Waiting.TryRead(out var queued));
        Assert.Equal(photo, queued);
        Assert.False(catalog.Waiting.TryRead(out _));   // asked again, queued once
        catalog.Find("/img/Products/7/a.jpg");
        Assert.False(catalog.Waiting.TryRead(out _));

        PhotoSizes.Make(photo);
        catalog.Done(photo);

        var after = catalog.Find("~/img/Products/7/a.jpg");
        Assert.NotNull(after);
        Assert.Equal([320, 640, 960, 1000], after.Sizes.Select(s => s.Width));
        Assert.StartsWith("/img/Products/7/a.w320.webp?v=", after.SrcSet);
        Assert.Contains(" 1000w", after.SrcSet);
        Assert.StartsWith("/img/Products/7/a.w640.webp", after.Pick(500));
        Assert.StartsWith("/img/Products/7/a.w1000.webp", after.Pick(1280));   // the largest when none is wide enough
        Assert.Equal("/img/Products/7/a.jpg", catalog.Existing("img/Products/7/a.jpg"));
    }

    [Fact]
    public void The_catalog_reads_nothing_outside_the_site()
    {
        File.WriteAllBytes(Path.Combine(_root, "secret.jpg"), [1, 2, 3]);
        var catalog = Catalog();

        Assert.Null(catalog.Find("/../secret.jpg"));
        Assert.Null(catalog.Find("img/../../secret.jpg"));
        Assert.Null(catalog.Find("/img/Products/7/missing.jpg"));
        Assert.Null(catalog.Existing(null));
        Assert.Equal("https://cdn.example.com/a.jpg", catalog.Existing("https://cdn.example.com/a.jpg"));
        Assert.False(catalog.Waiting.TryRead(out _));
    }

    [Fact]
    public void The_tag_writes_a_picture_once_sizes_exist()
    {
        var photo = Photo("a.jpg", 1000, 1250);
        var catalog = Catalog();

        // No sizes yet: the photo alone, with its pixel size
        var plain = Render(catalog, "/img/Products/7/a.jpg", later: false, ("sizes", "50vw"));
        Assert.StartsWith("/img/Products/7/a.jpg?v=", plain.Attributes["src"].Value.ToString());
        Assert.Equal("1000", plain.Attributes["width"].Value.ToString());
        Assert.False(plain.Attributes.ContainsName("sizes"));
        Assert.True(plain.PreElement.IsEmptyOrWhiteSpace);

        PhotoSizes.Make(photo);
        catalog.Done(photo);

        var sized = Render(catalog, "/img/Products/7/a.jpg", later: false, ("sizes", "50vw"), ("width", "800"), ("height", "1000"));
        var before = Html(sized.PreElement);
        Assert.StartsWith("<picture class=\"kk-photo\"><source", before);
        Assert.Contains("type=\"image/webp\"", before);
        Assert.Contains("srcset=\"/img/Products/7/a.w320.webp?v=", before);
        Assert.Contains("sizes=\"50vw\"", before);
        Assert.Equal("</picture>", Html(sized.PostElement));
        Assert.Equal("800", sized.Attributes["width"].Value.ToString());   // the tag's own size wins

        // Later: nothing downloads until a script copies the addresses into place
        var later = Render(catalog, "/img/Products/7/a.jpg", later: true);
        Assert.False(later.Attributes.ContainsName("src"));
        Assert.True(later.Attributes.ContainsName("data-kk-src"));
        Assert.Contains("data-kk-srcset=", Html(later.PreElement));
        Assert.DoesNotContain(" srcset=", Html(later.PreElement));

        // A photo that isn't there writes nothing
        var missing = Render(catalog, "/img/Products/7/missing.jpg", later: false);
        Assert.Null(missing.TagName);
    }

    private string Photo(string name, int width, int height)
    {
        var path = Path.Combine(_web, "img", "Products", "7", name);
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(44, 95, 126));
            canvas.DrawCircle(width / 2f, height / 2f, width / 3f, new SKPaint { Color = new SKColor(224, 122, 95) });
        }
        using var data = SKImage.FromBitmap(bitmap).Encode(SKEncodedImageFormat.Jpeg, 85);
        File.WriteAllBytes(path, data.ToArray());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));   // older than the sizes made next
        return path;
    }

    private PhotoCatalog Catalog() =>
        new(new FakeWebEnvironment(_web), new MemoryCache(new MemoryCacheOptions()), NullLogger<PhotoCatalog>.Instance);

    private static TagHelperOutput Render(IPhotoCatalog catalog, string photo, bool later, params (string Name, string Value)[] attributes)
    {
        var all = new TagHelperAttributeList(attributes.Select(a => new TagHelperAttribute(a.Name, a.Value)));
        var context = new TagHelperContext("img", all, new Dictionary<object, object>(), Guid.NewGuid().ToString("N"));
        var output = new TagHelperOutput("img", new TagHelperAttributeList(all),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        new PhotoTagHelper(catalog) { Photo = photo, Later = later }.Process(context, output);
        return output;
    }

    private static string Html(TagHelperContent content)
    {
        using var writer = new StringWriter();
        content.WriteTo(writer, System.Text.Encodings.Web.HtmlEncoder.Default);
        return writer.ToString();
    }

    private sealed class FakeWebEnvironment(string webRoot) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = webRoot;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Kokomija.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetDirectoryName(webRoot)!;
        public string EnvironmentName { get; set; } = "Test";
    }
}
