using XRiftPhotoOrganizer.Core.Models;
using XRiftPhotoOrganizer.Core.Services;
using Xunit;

namespace XRiftPhotoOrganizer.Tests;

public sealed class PhotoOrganizerServiceTests : IDisposable
{
    private static readonly TimeZoneInfo Jst =
        TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "Japan Standard Time", "JST");

    private readonly string _rootDir;
    private readonly string _watchDir;
    private readonly string _destDir;

    public PhotoOrganizerServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "XRiftPhotoOrganizer_Tests_" + Guid.NewGuid().ToString("N"));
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
        DuplicatePolicy = DuplicateFilePolicy.Rename
    };

    [Fact]
    public async Task OrganizeFileAsync_MovesPhotoIntoYearMonthSubfolder_AndUndoRestoresIt()
    {
        var service = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(30), maxReadyAttempts: 5);
        var settings = CreateSettings();

        string src = Path.Combine(_watchDir, "xrift-photo-2026-12-08T15-10-58-529Z.png");
        await File.WriteAllBytesAsync(src, new byte[] { 137, 80, 78, 71, 1, 2, 3, 4 });

        var record = await service.OrganizeFileAsync(src, settings);

        Assert.NotNull(record);
        Assert.Equal(OrganizeStatus.Moved, record!.Status);
        Assert.Equal("2026-12", record.FolderLabel);
        Assert.False(File.Exists(src));
        Assert.True(File.Exists(record.DestinationPath));
        Assert.Equal(Path.Combine(_destDir, "2026-12", "xrift-photo-2026-12-08T15-10-58-529Z.png"), record.DestinationPath);

        // Undo
        var (undone, _) = await service.UndoRecordAsync(record);
        Assert.True(undone);
        Assert.Equal(OrganizeStatus.Undone, record.Status);
        Assert.True(File.Exists(src));
        Assert.False(File.Exists(record.DestinationPath));
    }

    [Fact]
    public async Task OrganizeFileAsync_DuplicateCollision_RenamesWhenPolicyIsRename()
    {
        var service = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(30), maxReadyAttempts: 5);
        var settings = CreateSettings();
        settings.DuplicatePolicy = DuplicateFilePolicy.Rename;

        string monthDir = Path.Combine(_destDir, "2026-10");
        Directory.CreateDirectory(monthDir);
        string existing = Path.Combine(monthDir, "XRift_TiltShift_20261021_162603_060.png");
        await File.WriteAllBytesAsync(existing, new byte[] { 1, 2, 3 });

        string src = Path.Combine(_watchDir, "XRift_TiltShift_20261021_162603_060.png");
        await File.WriteAllBytesAsync(src, new byte[] { 4, 5, 6, 7 });

        var record = await service.OrganizeFileAsync(src, settings);

        Assert.NotNull(record);
        Assert.Equal(OrganizeStatus.Moved, record!.Status);
        Assert.Equal("XRift_TiltShift_20261021_162603_060 (1).png", record.FileName);
        Assert.True(File.Exists(existing));
        Assert.True(File.Exists(record.DestinationPath));
        Assert.False(File.Exists(src));
    }

    [Fact]
    public async Task OrganizeFileAsync_DuplicateCollision_SkipsWhenPolicyIsSkip()
    {
        var service = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(30), maxReadyAttempts: 5);
        var settings = CreateSettings();
        settings.DuplicatePolicy = DuplicateFilePolicy.Skip;

        string monthDir = Path.Combine(_destDir, "2026-10");
        Directory.CreateDirectory(monthDir);
        string existing = Path.Combine(monthDir, "XRift_TiltShift_20261021_162603_060.png");
        await File.WriteAllBytesAsync(existing, new byte[] { 1, 2, 3 });

        string src = Path.Combine(_watchDir, "XRift_TiltShift_20261021_162603_060.png");
        await File.WriteAllBytesAsync(src, new byte[] { 4, 5, 6, 7 });

        var record = await service.OrganizeFileAsync(src, settings);

        Assert.NotNull(record);
        Assert.Equal(OrganizeStatus.Skipped, record!.Status);
        Assert.True(File.Exists(src));
    }

    [Fact]
    public async Task OrganizeFolderAsync_OrganizesUnorganizedFilesInDestinationRoot_AndLeavesNonMatches()
    {
        var service = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(20), maxReadyAttempts: 5);
        var settings = CreateSettings();

        string photo1 = Path.Combine(_destDir, "xrift-photo-2026-05-29T13-44-22-690Z.png");
        string photo2 = Path.Combine(_destDir, "XRift_TiltShift_20261021_235953_936.png");
        string note = Path.Combine(_destDir, "readme.txt");
        await File.WriteAllBytesAsync(photo1, new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(photo2, new byte[] { 1, 2, 3 });
        await File.WriteAllTextAsync(note, "keep me");

        var preview = service.PreviewFolder(_destDir, settings);
        Assert.Equal(2, preview.Count);

        var results = await service.OrganizeFolderAsync(_destDir, settings);
        Assert.Equal(2, results.Count);
        Assert.True(File.Exists(Path.Combine(_destDir, "2026-05", "xrift-photo-2026-05-29T13-44-22-690Z.png")));
        Assert.True(File.Exists(Path.Combine(_destDir, "2026-10", "XRift_TiltShift_20261021_235953_936.png")));
        Assert.True(File.Exists(note));
    }

    [Fact]
    public async Task OrganizeFileAsync_WaitsForLockedFileToBeReleased()
    {
        var service = new PhotoOrganizerService(Jst, TimeSpan.FromMilliseconds(40), maxReadyAttempts: 15);
        var settings = CreateSettings();

        string src = Path.Combine(_watchDir, "xrift-photo-2026-08-07T13-47-55-389Z.png");
        var lockStream = new FileStream(src, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        await lockStream.WriteAsync(new byte[] { 1, 2, 3, 4 });
        await lockStream.FlushAsync();

        var organizeTask = service.OrganizeFileAsync(src, settings, waitForStability: true);

        // Hold exclusive lock briefly, then release as a browser would after download finishes.
        await Task.Delay(180);
        await lockStream.DisposeAsync();

        var record = await organizeTask;
        Assert.NotNull(record);
        Assert.Equal(OrganizeStatus.Moved, record!.Status);
        Assert.True(File.Exists(Path.Combine(_destDir, "2026-08", "xrift-photo-2026-08-07T13-47-55-389Z.png")));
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
