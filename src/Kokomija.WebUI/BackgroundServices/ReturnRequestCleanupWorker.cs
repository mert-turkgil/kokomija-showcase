using Kokomija.Services;

namespace Kokomija.BackgroundServices;

/// <summary>
/// Runs daily: moves return photos out of the old public folder, deletes those past their time (ReturnPhotoRules) and
/// clears /img/temp. A closed return keeps its photos: they're the shop's evidence. What it did is added to the system report
/// (<see cref="ISystemReportLedger"/>), which goes out every three months; it sends no e-mail of its own.
/// </summary>
public class ReturnRequestCleanupWorker : BackgroundService
{
    private readonly ILogger<ReturnRequestCleanupWorker> _logger;
    private readonly IServiceProvider _serviceProvider;

    public ReturnRequestCleanupWorker(
        ILogger<ReturnRequestCleanupWorker> logger,
        IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Return Request Cleanup Worker starting — runs daily");

        // Initial delay (15 minutes after startup)
        await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PerformCleanupAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during return request cleanup");
            }

            await Task.Delay(TimeSpan.FromDays(1), stoppingToken);
        }
    }

    private async Task PerformCleanupAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var photos = scope.ServiceProvider.GetRequiredService<IReturnPhotos>();
        var ledger = scope.ServiceProvider.GetRequiredService<ISystemReportLedger>();
        var tempPath = Path.Combine(scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>().WebRootPath, "img", "temp");

        var errors = new List<string>();
        var moved = await Step("moving old return photos", photos.MoveOldPhotosAsync, errors);
        var deleted = await Step("deleting expired return photos", () => photos.SweepAsync(), errors);
        var temp = await Step("clearing temporary files", () => Task.FromResult(ClearTemp(tempPath)), errors);

        _logger.LogInformation("Return cleanup: {Moved} photos moved, {Deleted} deleted, {Temp} temp files removed", moved, deleted, temp);
        await ledger.AddCleanupAsync(moved, deleted, temp, errors);
    }

    private async Task<int> Step(string name, Func<Task<int>> work, List<string> errors)
    {
        try
        {
            return await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Return cleanup failed while {Step}", name);
            errors.Add($"{name}: {ex.Message}");
            return 0;
        }
    }

    private static int ClearTemp(string folder)
    {
        if (!Directory.Exists(folder)) return 0;

        var removed = 0;
        foreach (var file in Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories))
        {
            if (File.GetCreationTimeUtc(file) >= DateTime.UtcNow.AddHours(-24)) continue;
            File.Delete(file);
            removed++;
        }
        return removed;
    }
}
