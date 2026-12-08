using System.Collections.Concurrent;
using XRiftPhotoOrganizer.Core.Models;
using XRiftPhotoOrganizer.Core.Services;
using Xunit;

namespace XRiftPhotoOrganizer.Tests;

public sealed class FolderWatcherServiceTests : IDisposable
{
    private static readonly TimeZoneInfo Jst =
        TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "Japan Standard Time", "JST");

    private readonly string _rootDir;
    private readonly string _watchDir;
    private readonly string _destDir;

    public FolderWatcherServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "XRiftWatcher_Tests_" + Guid.NewGuid().ToString("N"));
        _watchDir = Path.Combine(_rootDir, "Downloads");
        _destDir = Path.Combine(_rootDir, "XRift");
        Directory.CreateDirectory(_watchDir);
        Directory.CreateDirectory(_destDir);
    }

    private AppSettings CreateSettings() => new()
    {
        WatchFolder = _watchDir,
        DestinationFolder = _destDir,
        RegexPatternsText = AppSettings.DefaultRegexPatternsText,
        RegexIgnoreCase = true,
        FolderDateFormat = "yyyy-MM",
        DateSource = DateSourceMode.FilenameFirst,
        ConvertUtcFilenameToLocalTime = true,
        MonitoringEnabled = true
    };

    [Fact]
    public async Task Watcher_AutomaticallyOrganizesCreatedAndBrowserRenamedPhotos()
    {
        var organizer = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(40), maxReadyAttempts: 10);
        using var watcher = new FolderWatcherService(organizer, TimeSpan.FromMilliseconds(80));

        var received = new ConcurrentQueue<OrganizeRecord>();
        var twoMovedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.PhotoOrganized += record =>
        {
            received.Enqueue(record);
            if (received.Count >= 2)
            {
                twoMovedTcs.TrySetResult();
            }
        };

        watcher.ApplySettings(CreateSettings());
        Assert.Equal(WatcherState.Running, watcher.CurrentStatus.State);

        // 1. Direct photo creation
        string directPhoto = Path.Combine(_watchDir, "xrift-photo-2026-12-08T15-10-58-529Z.png");
        await File.WriteAllBytesAsync(directPhoto, new byte[] { 137, 80, 78, 71, 9, 9 });

        // 2. Simulated Chrome download (.crdownload -> rename to .png)
        string crDownload = Path.Combine(_watchDir, "Unconfirmed 12345.crdownload");
        string finalPhoto = Path.Combine(_watchDir, "XRift_TiltShift_20261021_162603_060.png");
        await File.WriteAllBytesAsync(crDownload, new byte[] { 137, 80, 78, 71, 7, 7 });
        await Task.Delay(50);
        File.Move(crDownload, finalPhoto);

        // 3. Non-XRift PDF should stay untouched
        string pdfFile = Path.Combine(_watchDir, "XRift_Document.pdf");
        await File.WriteAllBytesAsync(pdfFile, new byte[] { 37, 80, 68, 70 });

        var completed = await Task.WhenAny(twoMovedTcs.Task, Task.Delay(5000));
        Assert.Same(twoMovedTcs.Task, completed);

        Assert.True(File.Exists(Path.Combine(_destDir, "2026-12", "xrift-photo-2026-12-08T15-10-58-529Z.png")));
        Assert.True(File.Exists(Path.Combine(_destDir, "2026-10", "XRift_TiltShift_20261021_162603_060.png")));
        Assert.True(File.Exists(pdfFile));
    }

    [Fact]
    public async Task Watcher_SuppressPathTemporarily_PreventsBounceBackOnUndo()
    {
        var organizer = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(40), maxReadyAttempts: 10);
        using var watcher = new FolderWatcherService(organizer, TimeSpan.FromMilliseconds(80));

        int organizedEvents = 0;
        watcher.PhotoOrganized += _ => Interlocked.Increment(ref organizedEvents);
        watcher.ApplySettings(CreateSettings());

        string restoredFile = Path.Combine(_watchDir, "xrift-photo-2026-09-02T12-56-23-486Z.png");
        watcher.SuppressPathTemporarily(restoredFile, TimeSpan.FromSeconds(3));

        await File.WriteAllBytesAsync(restoredFile, new byte[] { 1, 2, 3, 4 });
        await Task.Delay(350);

        Assert.Equal(0, organizedEvents);
        Assert.True(File.Exists(restoredFile));
    }

    [Fact]
    public async Task Watcher_PausePreventsAutoMove()
    {
        var organizer = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(40), maxReadyAttempts: 10);
        using var watcher = new FolderWatcherService(organizer, TimeSpan.FromMilliseconds(80));

        watcher.ApplySettings(CreateSettings());
        watcher.Pause();
        Assert.Equal(WatcherState.Paused, watcher.CurrentStatus.State);

        string photo = Path.Combine(_watchDir, "xrift-photo-2026-07-08T13-05-13-368Z.png");
        await File.WriteAllBytesAsync(photo, new byte[] { 1, 2, 3, 4 });
        await Task.Delay(300);

        Assert.True(File.Exists(photo));
        Assert.False(Directory.Exists(Path.Combine(_destDir, "2026-07")));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
            {
                Directory.Delete(_rootDir, recursive: true);
            }
        }
        catch { }
    }
}
