using XRiftPhotoOrganizer.Core.Models;
using XRiftPhotoOrganizer.Core.Services;
using Xunit;

namespace XRiftPhotoOrganizer.Tests;

public sealed class PhotoMatcherTests
{
    private static readonly TimeZoneInfo Jst =
        TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "Japan Standard Time", "JST");

    private static AppSettings CreateDefaultSettings() => new()
    {
        WatchFolder = @"C:\Temp\Downloads",
        DestinationFolder = @"C:\Temp\XRift",
        RegexPatternsText = AppSettings.DefaultRegexPatternsText,
        RegexIgnoreCase = true,
        FolderDateFormat = "yyyy-MM",
        DateSource = DateSourceMode.FilenameFirst,
        ConvertUtcFilenameToLocalTime = true
    };

    [Theory]
    [InlineData("xrift-photo-2026-05-29T13-44-22-690Z.png", "2026-05")]
    [InlineData("xrift-photo-2026-10-14T16-28-49-832Z.png", "2026-10")]
    [InlineData("xrift-photo-2026-12-08T15-10-58-529Z.png", "2026-12")]
    [InlineData("xrift-photo-2026-05-29T13-44-22-690Z (1).png", "2026-05")]
    [InlineData("XRift_TiltShift_20261021_162603_060.png", "2026-10")]
    [InlineData("XRift_TiltShift_20261022_000911_699.png", "2026-10")]
    [InlineData("XRift_TiltShift_20261022_000911_699 (2).jpg", "2026-10")]
    public void DefaultPatterns_MatchRealXRiftPhotos(string fileName, string expectedFolder)
    {
        var matcher = new PhotoMatcher(CreateDefaultSettings(), Jst);

        var eval = matcher.Evaluate(fileName);

        Assert.True(eval.IsMatch);
        Assert.True(eval.DateFromFilename);
        Assert.Equal(expectedFolder, eval.RelativeFolderPath);
    }

    [Theory]
    [InlineData("XRift_Document.pdf")]
    [InlineData("XRift_Manual_v1.pdf")]
    [InlineData("xrift-logo.svg")]
    [InlineData("xrift_motion_sample.vrma")]
    [InlineData("xrift-drone-cam-20260829-005322.webm")]
    [InlineData("IMG_20261208_120000.png")]
    [InlineData("xrift-photo-2026-12-08T15-10-58-529Z.png.crdownload")]
    [InlineData("xrift-photo-2026-12-08T15-10-58-529Z.png.part")]
    public void DefaultPatterns_RejectNonXRiftPhotosAndTempDownloads(string fileName)
    {
        var matcher = new PhotoMatcher(CreateDefaultSettings(), Jst);

        var eval = matcher.Evaluate(fileName);

        Assert.False(eval.IsMatch);
    }

    [Fact]
    public void TemporaryDownloadFiles_AreAlwaysRejectedEvenWithBroadRegex()
    {
        var settings = CreateDefaultSettings();
        settings.RegexPatternsText = "^xrift-photo-";
        var matcher = new PhotoMatcher(settings, Jst);

        Assert.False(matcher.Evaluate("xrift-photo-2026-12-08T15-10-58-529Z.png.crdownload").IsMatch);
        Assert.False(matcher.Evaluate("xrift-photo-2026-12-08T15-10-58-529Z.png.tmp").IsMatch);
        Assert.True(matcher.Evaluate("xrift-photo-2026-12-08T15-10-58-529Z.png").IsMatch);
    }

    [Fact]
    public void UtcFilename_MonthRollover_ConvertsToLocalTimeWhenEnabled()
    {
        // 2026-11-30 15:10:00 UTC == 2026-12-01 00:10:00 JST
        const string fileName = "xrift-photo-2026-11-30T15-10-00-000Z.png";

        var localSettings = CreateDefaultSettings();
        localSettings.ConvertUtcFilenameToLocalTime = true;
        var localMatcher = new PhotoMatcher(localSettings, Jst);
        var localEval = localMatcher.Evaluate(fileName);
        Assert.True(localEval.IsMatch);
        Assert.Equal("2026-12", localEval.RelativeFolderPath);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 10, 0), localEval.ExtractedDate);

        var utcSettings = CreateDefaultSettings();
        utcSettings.ConvertUtcFilenameToLocalTime = false;
        var utcMatcher = new PhotoMatcher(utcSettings, Jst);
        var utcEval = utcMatcher.Evaluate(fileName);
        Assert.True(utcEval.IsMatch);
        Assert.Equal("2026-11", utcEval.RelativeFolderPath);
        Assert.Equal(new DateTime(2026, 11, 30, 15, 10, 0), utcEval.ExtractedDate);
    }

    [Theory]
    [InlineData(@"yyyy\MM", "2026\\10")]
    [InlineData("yyyy/MM", "2026\\10")]
    [InlineData(@"yyyy\yyyy-MM", "2026\\2026-10")]
    [InlineData("yyyy年MM月", "2026年10月")]
    [InlineData("yyyyMM", "202610")]
    public void CustomFolderFormats_ProduceExpectedSubfolders(string format, string expected)
    {
        var settings = CreateDefaultSettings();
        settings.FolderDateFormat = format;
        var matcher = new PhotoMatcher(settings, Jst);

        var eval = matcher.Evaluate("XRift_TiltShift_20261021_162603_060.png");
        Assert.True(eval.IsMatch);
        Assert.Equal(expected.Replace('\\', Path.DirectorySeparatorChar), eval.RelativeFolderPath);
    }

    [Fact]
    public void DateSource_FileTimestampOnly_UsesFallbackTimestamp()
    {
        var settings = CreateDefaultSettings();
        settings.DateSource = DateSourceMode.FileTimestampOnly;
        var matcher = new PhotoMatcher(settings, Jst);

        var eval = matcher.Evaluate("xrift-photo-2026-05-29T13-44-22-690Z.png", new DateTime(2026, 9, 15, 10, 0, 0));
        Assert.True(eval.IsMatch);
        Assert.False(eval.DateFromFilename);
        Assert.Equal("2026-09", eval.RelativeFolderPath);
    }

    [Fact]
    public void ValidatePatterns_ReportsInvalidRegexLineNumber()
    {
        string patterns = "# comment\n^xrift-photo-.*\\.png$\n^[invalid(\n";
        var errors = PhotoMatcher.ValidatePatterns(patterns, ignoreCase: true);

        Assert.Single(errors);
        Assert.Equal(3, errors[0].LineNumber);
    }

    [Fact]
    public void ValidateFolderDateFormat_RejectsPathTraversal()
    {
        Assert.NotNull(PhotoMatcher.ValidateFolderDateFormat(@"..\yyyy-MM"));
        Assert.NotNull(PhotoMatcher.ValidateFolderDateFormat(@"\yyyy-MM"));
        Assert.NotNull(PhotoMatcher.ValidateFolderDateFormat(@"yyyy\..\MM"));
        Assert.Null(PhotoMatcher.ValidateFolderDateFormat("yyyy-MM"));
        Assert.Null(PhotoMatcher.ValidateFolderDateFormat(@"yyyy\MM"));
        Assert.Null(PhotoMatcher.ValidateFolderDateFormat("yyyy年MM月"));
    }
}
