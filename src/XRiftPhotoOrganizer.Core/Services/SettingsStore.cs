using System.Text.Json;
using System.Text.Json.Serialization;
using XRiftPhotoOrganizer.Core.Models;

namespace XRiftPhotoOrganizer.Core.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;

    public SettingsStore(string? baseDirectory = null)
    {
        string dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? KnownFoldersHelper.GetDefaultAppDataDirectory()
            : baseDirectory;
        Directory.CreateDirectory(dir);
        _settingsFilePath = Path.Combine(dir, "settings.json");
    }

    public string SettingsFilePath => _settingsFilePath;

    public (AppSettings Settings, bool IsFirstRun) Load()
    {
        if (!File.Exists(_settingsFilePath))
        {
            var defaults = CreateDefaultSettings();
            return (defaults, true);
        }

        try
        {
            string json = File.ReadAllText(_settingsFilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
            {
                return (CreateDefaultSettings(), true);
            }

            if (string.IsNullOrWhiteSpace(loaded.WatchFolder))
            {
                loaded.WatchFolder = KnownFoldersHelper.GetDefaultDownloadsFolder();
            }

            if (string.IsNullOrWhiteSpace(loaded.DestinationFolder))
            {
                loaded.DestinationFolder = KnownFoldersHelper.GetDefaultXRiftPicturesFolder();
            }

            if (string.IsNullOrWhiteSpace(loaded.FolderDateFormat))
            {
                loaded.FolderDateFormat = "yyyy-MM";
            }

            if (string.IsNullOrWhiteSpace(loaded.RegexPatternsText))
            {
                loaded.RegexPatternsText = AppSettings.DefaultRegexPatternsText;
            }

            return (loaded, false);
        }
        catch
        {
            return (CreateDefaultSettings(), true);
        }
    }

    public void Save(AppSettings settings)
    {
        string? dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string tempPath = _settingsFilePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsFilePath, overwrite: true);
    }

    public static AppSettings CreateDefaultSettings() => new()
    {
        WatchFolder = KnownFoldersHelper.GetDefaultDownloadsFolder(),
        DestinationFolder = KnownFoldersHelper.GetDefaultXRiftPicturesFolder(),
        RegexPatternsText = AppSettings.DefaultRegexPatternsText,
        RegexIgnoreCase = true,
        FolderDateFormat = "yyyy-MM",
        DateSource = DateSourceMode.FilenameFirst,
        ConvertUtcFilenameToLocalTime = true,
        DuplicatePolicy = DuplicateFilePolicy.Rename,
        ShowNotifications = true,
        ScanWatchFolderOnStartup = false,
        MinimizeToTrayOnClose = true,
        MonitoringEnabled = true
    };
}
