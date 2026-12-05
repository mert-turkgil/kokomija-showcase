using Kokomija.Data;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

public class ReturnPhotosTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 5, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "kk-return-photos-" + Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly ReturnPhotos _photos;

    private string Private => Path.Combine(_root, "private", "returns");
    private string OldFolder => Path.Combine(_root, "wwwroot", "img", "ReturnRequests");

    public ReturnPhotosTests()
    {
        Directory.CreateDirectory(Private);
        Directory.CreateDirectory(OldFolder);

        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        _services = collection.BuildServiceProvider();
        _scope = _services.CreateScope();
        _db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var unitOfWork = new UnitOfWork(_db, _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
        _photos = new ReturnPhotos(unitOfWork, new HostingEnvironment { ContentRootPath = _root }, NullLogger<ReturnPhotos>.Instance);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static string Touch(string folder, string name, DateTime? createdUtc = null)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[] { 1 });
        File.SetCreationTimeUtc(path, createdUtc ?? Now.AddYears(-5));
        return path;
    }

    private ReturnRequest Request(ReturnRequestStatus status, DateTime requested, DateTime? reviewed = null, string description = "")
    {
        var request = new ReturnRequest
        {
            OrderId = 1, OrderItemId = 1, UserId = "u", Reason = "Other", Description = description,
            Status = status, RequestedAt = requested, ReviewedAt = reviewed
        };
        _db.ReturnRequests.Add(request);
        _db.SaveChanges();
        return request;
    }

    private void Row(ReturnRequest request, string stored)
    {
        _db.ReturnRequestImages.Add(new ReturnRequestImage { ReturnRequestId = request.Id, ImageUrl = stored });
        _db.SaveChanges();
    }

    [Fact]
    public async Task Old_photos_leave_the_public_folder_and_nothing_is_lost()
    {
        Touch(OldFolder, "a.jpg");
        Touch(OldFolder, "b.jpg");
        var request = Request(ReturnRequestStatus.Pending, Now, description:
            "<p>Za małe</p><p><a href=\"/img/ReturnRequests/b.jpg\" target=\"_blank\" rel=\"noopener\"><img src=\"/img/ReturnRequests/b.jpg\" alt=\"\"></a></p>");
        Row(request, "/img/ReturnRequests/a.jpg");

        Assert.Equal(2, await _photos.MoveOldPhotosAsync());

        Assert.Empty(Directory.GetFiles(OldFolder));
        Assert.True(File.Exists(Path.Combine(Private, "a.jpg")));
        Assert.True(File.Exists(Path.Combine(Private, "b.jpg")));
        Assert.Equal(new[] { "a.jpg", "b.jpg" }, _db.ReturnRequestImages.Select(i => i.ImageUrl).OrderBy(u => u).ToArray());
        Assert.Equal("<p>Za małe</p>", _db.ReturnRequests.Single().Description);
    }

    [Fact]
    public async Task Moving_twice_changes_nothing()
    {
        Touch(OldFolder, "a.jpg");
        Row(Request(ReturnRequestStatus.Pending, Now), "/img/ReturnRequests/a.jpg");

        await _photos.MoveOldPhotosAsync();
        Assert.Equal(0, await _photos.MoveOldPhotosAsync());
        Assert.Equal(1, _db.ReturnRequestImages.Count());
    }

    [Fact]
    public async Task A_photo_still_waiting_to_move_can_be_shown()
    {
        var path = Touch(OldFolder, "a.jpg");
        Row(Request(ReturnRequestStatus.Pending, Now), "/img/ReturnRequests/a.jpg");

        Assert.Equal(path, _photos.PathOf("/img/ReturnRequests/a.jpg"));
        await _photos.MoveOldPhotosAsync();
        Assert.Equal(Path.Combine(Private, "a.jpg"), _photos.PathOf("a.jpg"));
    }

    [Theory]
    [InlineData("missing.jpg")]
    [InlineData("../../appsettings.json")]
    [InlineData("..\\..\\appsettings.json")]
    public void A_stored_name_can_not_reach_outside_the_folders(string stored)
    {
        File.WriteAllText(Path.Combine(_root, "appsettings.json"), "{}");
        Assert.Null(_photos.PathOf(stored));
    }

    [Theory]
    [InlineData(ReturnRequestStatus.Pending, 60, false)]
    [InlineData(ReturnRequestStatus.UnderReview, 60, false)]
    [InlineData(ReturnRequestStatus.Completed, 23, false)]
    [InlineData(ReturnRequestStatus.Completed, 25, true)]
    [InlineData(ReturnRequestStatus.Rejected, 23, false)]
    [InlineData(ReturnRequestStatus.Rejected, 25, true)]
    public void A_closed_return_keeps_its_photos_for_two_years(ReturnRequestStatus status, int monthsAgo, bool expired)
    {
        var closed = Now.AddMonths(-monthsAgo);
        var request = new ReturnRequest { Status = status, RequestedAt = closed, ReviewedAt = closed };
        Assert.Equal(expired, ReturnPhotoRules.Expired(request, Now));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(31, true)]
    public void A_return_called_off_keeps_them_a_month(int daysAgo, bool expired)
    {
        var request = new ReturnRequest { Status = ReturnRequestStatus.Cancelled, RequestedAt = Now.AddDays(-daysAgo) };
        Assert.Equal(expired, ReturnPhotoRules.Expired(request, Now));
    }

    [Fact]
    public async Task The_sweep_deletes_what_is_past_its_time_and_nothing_else()
    {
        Row(Request(ReturnRequestStatus.Completed, Now.AddYears(-3), Now.AddYears(-3)), "old.jpg");
        Row(Request(ReturnRequestStatus.Completed, Now.AddMonths(-3), Now.AddMonths(-3)), "recent.jpg");
        Touch(Private, "old.jpg");
        Touch(Private, "recent.jpg");

        await _photos.SweepAsync(Now);

        Assert.False(File.Exists(Path.Combine(Private, "old.jpg")));
        Assert.True(File.Exists(Path.Combine(Private, "recent.jpg")));
        Assert.Equal("recent.jpg", _db.ReturnRequestImages.Single().ImageUrl);
    }

    [Fact]
    public async Task A_file_shared_by_one_form_stays_while_any_item_needs_it()
    {
        Row(Request(ReturnRequestStatus.Cancelled, Now.AddYears(-1)), "shared.jpg");
        Row(Request(ReturnRequestStatus.Pending, Now.AddYears(-1)), "shared.jpg");
        Touch(Private, "shared.jpg");

        await _photos.SweepAsync(Now);

        Assert.True(File.Exists(Path.Combine(Private, "shared.jpg")));
        Assert.Equal(1, _db.ReturnRequestImages.Count());
    }

    [Fact]
    public async Task A_file_nothing_points_at_goes_unless_it_is_new()
    {
        Touch(Private, "orphan.jpg");
        Touch(Private, "being-saved.jpg", Now.AddHours(-1));

        Assert.Equal(1, await _photos.SweepAsync(Now));

        Assert.False(File.Exists(Path.Combine(Private, "orphan.jpg")));
        Assert.True(File.Exists(Path.Combine(Private, "being-saved.jpg")));
    }
}
