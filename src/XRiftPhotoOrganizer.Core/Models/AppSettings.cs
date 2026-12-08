namespace XRiftPhotoOrganizer.Core.Models;

public enum DateSourceMode
{
    FilenameFirst = 0,
    FileTimestampOnly = 1
}

public enum DuplicateFilePolicy
{
    Rename = 0,
    Skip = 1
}

public sealed class AppSettings
{
    public const string DefaultRegexPatternsText =
        "# XRift 標準写真 (例: xrift-photo-2026-12-08T15-10-58-529Z.png)\r\n" +
        @"^xrift-photo-\d{4}-\d{2}-\d{2}T\d{2}-\d{2}-\d{2}-\d{3}Z(?: \(\d+\))?\.(?:png|jpe?g|webp)$" + "\r\n" +
        "# XRift TiltShift 写真 (例: XRift_TiltShift_20261021_162603_060.png)\r\n" +
        @"^XRift_TiltShift_\d{8}_\d{6}_\d{3}(?: \(\d+\))?\.(?:png|jpe?g|webp)$";

    public string WatchFolder { get; set; } = string.Empty;
    public string DestinationFolder { get; set; } = string.Empty;
    public string RegexPatternsText { get; set; } = DefaultRegexPatternsText;
    public bool RegexIgnoreCase { get; set; } = true;
    public string FolderDateFormat { get; set; } = "yyyy-MM";
    public DateSourceMode DateSource { get; set; } = DateSourceMode.FilenameFirst;
    public bool ConvertUtcFilenameToLocalTime { get; set; } = true;
    public DuplicateFilePolicy DuplicatePolicy { get; set; } = DuplicateFilePolicy.Rename;
    public bool ShowNotifications { get; set; } = true;
    public bool ScanWatchFolderOnStartup { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool MonitoringEnabled { get; set; } = true;

    public AppSettings Clone() => new()
    {
        WatchFolder = WatchFolder,
        DestinationFolder = DestinationFolder,
        RegexPatternsText = RegexPatternsText,
        RegexIgnoreCase = RegexIgnoreCase,
        FolderDateFormat = FolderDateFormat,
        DateSource = DateSource,
        ConvertUtcFilenameToLocalTime = ConvertUtcFilenameToLocalTime,
        DuplicatePolicy = DuplicatePolicy,
        ShowNotifications = ShowNotifications,
        ScanWatchFolderOnStartup = ScanWatchFolderOnStartup,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        MonitoringEnabled = MonitoringEnabled
    };
}
