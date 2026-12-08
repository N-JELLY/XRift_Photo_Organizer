using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using XRiftPhotoOrganizer.App.Services;
using XRiftPhotoOrganizer.Core.Models;
using XRiftPhotoOrganizer.Core.Services;

namespace XRiftPhotoOrganizer.App.ViewModels;

public sealed class HistoryItemViewModel : INotifyPropertyChanged
{
    public HistoryItemViewModel(OrganizeRecord record)
    {
        Record = record;
    }

    public OrganizeRecord Record { get; }

    public string TimeText => Record.ProcessedAt.ToString("yyyy/MM/dd HH:mm:ss");
    public string FileName => Record.FileName;
    public string FolderLabel => string.IsNullOrWhiteSpace(Record.FolderLabel) ? "-" : Record.FolderLabel;
    public string Message => Record.Message;

    public string StatusLabel => Record.Status switch
    {
        OrganizeStatus.Moved => "移動済み",
        OrganizeStatus.Skipped => "スキップ",
        OrganizeStatus.Undone => "元に戻し済み",
        OrganizeStatus.Failed => "失敗",
        _ => Record.Status.ToString()
    };

    public string StatusBadgeBackground => Record.Status switch
    {
        OrganizeStatus.Moved => "#DCFCE7",
        OrganizeStatus.Skipped => "#FEF3C7",
        OrganizeStatus.Undone => "#E2E8F0",
        OrganizeStatus.Failed => "#FEE2E2",
        _ => "#F1F5F9"
    };

    public string StatusBadgeForeground => Record.Status switch
    {
        OrganizeStatus.Moved => "#166534",
        OrganizeStatus.Skipped => "#92400E",
        OrganizeStatus.Undone => "#475569",
        OrganizeStatus.Failed => "#991B1B",
        _ => "#334155"
    };

    public bool CanUndo => Record.Status == OrganizeStatus.Moved;

    public bool CanOpenFolder =>
        !string.IsNullOrWhiteSpace(Record.DestinationPath) &&
        (Record.Status == OrganizeStatus.Moved || Record.Status == OrganizeStatus.Skipped);

    public void NotifyStatusUpdated()
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBadgeBackground));
        OnPropertyChanged(nameof(StatusBadgeForeground));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanOpenFolder));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record RegexScanPreviewItem(
    string FileName,
    bool IsMatch,
    string StatusText,
    string TargetFolder,
    string Note);

public sealed record ComboOption<T>(T Value, string DisplayName);

public sealed class MainViewModel : INotifyPropertyChanged
{
    private AppSettings _savedSettings;
    private WatcherStatusInfo _watcherStatus = new(WatcherState.Stopped, "停止中");
    private bool _isBusy;
    private string _busyMessage = string.Empty;

    // Editable settings fields
    private string _watchFolder = string.Empty;
    private string _destinationFolder = string.Empty;
    private string _regexPatternsText = string.Empty;
    private bool _regexIgnoreCase = true;
    private string _folderDateFormat = "yyyy-MM";
    private DateSourceMode _dateSource = DateSourceMode.FilenameFirst;
    private bool _convertUtcFilenameToLocalTime = true;
    private DuplicateFilePolicy _duplicatePolicy = DuplicateFilePolicy.Rename;
    private bool _showNotifications = true;
    private bool _scanWatchFolderOnStartup;
    private bool _minimizeToTrayOnClose = true;
    private bool _startWithWindows;

    // Validation & preview fields
    private string _regexValidationMessage = string.Empty;
    private bool _isRegexValid = true;
    private string _folderFormatPreview = string.Empty;
    private bool _isFolderFormatValid = true;
    private bool _hasUnsavedChanges;

    // Regex tester fields
    private string _testFileName = "xrift-photo-2026-12-08T15-10-58-529Z.png";
    private bool _testIsMatch;
    private string _testResultHeadline = string.Empty;
    private string _testMatchedPattern = string.Empty;
    private string _testExtractedDate = string.Empty;
    private string _testDestinationPreview = string.Empty;
    private string _testScanSummary = string.Empty;

    public MainViewModel(AppSettings initialSettings, IEnumerable<OrganizeRecord> initialHistory)
    {
        _savedSettings = initialSettings.Clone();
        _startWithWindows = StartupManager.IsAutoStartEnabled();

        FolderFormatPresets = new List<string>
        {
            "yyyy-MM",
            @"yyyy\MM",
            "yyyyMM",
            "yyyy年MM月",
            @"yyyy\yyyy-MM"
        };

        DateSourceOptions = new List<ComboOption<DateSourceMode>>
        {
            new(DateSourceMode.FilenameFirst, "ファイル名の日時を優先（取得不可時はファイル日時）"),
            new(DateSourceMode.FileTimestampOnly, "常にファイルの更新日時を使用")
        };

        DuplicatePolicyOptions = new List<ComboOption<DuplicateFilePolicy>>
        {
            new(DuplicateFilePolicy.Rename, "連番を付けて保存（推奨・上書き防止）"),
            new(DuplicateFilePolicy.Skip, "スキップして元フォルダに残す")
        };

        HistoryItems = new ObservableCollection<HistoryItemViewModel>(
            initialHistory.Select(r => new HistoryItemViewModel(r)));
        TestScanResults = new ObservableCollection<RegexScanPreviewItem>();

        LoadEditableFieldsFrom(_savedSettings);
        RecalculateValidationAndTest();
    }

    public IReadOnlyList<string> FolderFormatPresets { get; }
    public IReadOnlyList<ComboOption<DateSourceMode>> DateSourceOptions { get; }
    public IReadOnlyList<ComboOption<DuplicateFilePolicy>> DuplicatePolicyOptions { get; }
    public ObservableCollection<HistoryItemViewModel> HistoryItems { get; }
    public ObservableCollection<RegexScanPreviewItem> TestScanResults { get; }

    public AppSettings SavedSettings => _savedSettings;

    // Dashboard properties (reflect currently active saved settings)
    public string ActiveWatchFolder => _savedSettings.WatchFolder;
    public string ActiveDestinationFolder => _savedSettings.DestinationFolder;
    public int MovedCount => HistoryItems.Count(h => h.Record.Status == OrganizeStatus.Moved);
    public string LastProcessedText => HistoryItems.FirstOrDefault()?.TimeText ?? "まだ履歴がありません";
    public bool HasHistory => HistoryItems.Count > 0;
    public bool IsHistoryEmpty => HistoryItems.Count == 0;

    public WatcherStatusInfo WatcherStatus
    {
        get => _watcherStatus;
        set
        {
            _watcherStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusBadgeText));
            OnPropertyChanged(nameof(StatusDetailText));
            OnPropertyChanged(nameof(StatusDotColor));
            OnPropertyChanged(nameof(StatusPillBackground));
            OnPropertyChanged(nameof(StatusPillForeground));
            OnPropertyChanged(nameof(ToggleMonitoringButtonText));
            OnPropertyChanged(nameof(IsMonitoringActive));
        }
    }

    public bool IsMonitoringActive => _watcherStatus.State == WatcherState.Running;

    public string StatusBadgeText => _watcherStatus.State switch
    {
        WatcherState.Running => "監視中",
        WatcherState.Paused => "一時停止中",
        WatcherState.Error => "エラー",
        _ => "停止中"
    };

    public string StatusDetailText => _watcherStatus.Message;

    public string StatusDotColor => _watcherStatus.State switch
    {
        WatcherState.Running => "#22C55E",
        WatcherState.Paused => "#F59E0B",
        WatcherState.Error => "#EF4444",
        _ => "#94A3B8"
    };

    public string StatusPillBackground => _watcherStatus.State switch
    {
        WatcherState.Running => "#ECFDF5",
        WatcherState.Paused => "#FFFBEB",
        WatcherState.Error => "#FEF2F2",
        _ => "#F1F5F9"
    };

    public string StatusPillForeground => _watcherStatus.State switch
    {
        WatcherState.Running => "#065F46",
        WatcherState.Paused => "#92400E",
        WatcherState.Error => "#991B1B",
        _ => "#475569"
    };

    public string ToggleMonitoringButtonText =>
        _watcherStatus.State == WatcherState.Running ? "一時停止" : "監視を再開";

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
            }
        }
    }

    public bool IsNotBusy => !_isBusy;

    public string BusyMessage
    {
        get => _busyMessage;
        set => SetProperty(ref _busyMessage, value);
    }

    // Editable settings properties
    public string WatchFolder
    {
        get => _watchFolder;
        set { if (SetProperty(ref _watchFolder, value)) OnEditableSettingChanged(); }
    }

    public string DestinationFolder
    {
        get => _destinationFolder;
        set { if (SetProperty(ref _destinationFolder, value)) OnEditableSettingChanged(); }
    }

    public string RegexPatternsText
    {
        get => _regexPatternsText;
        set { if (SetProperty(ref _regexPatternsText, value)) OnEditableSettingChanged(); }
    }

    public bool RegexIgnoreCase
    {
        get => _regexIgnoreCase;
        set { if (SetProperty(ref _regexIgnoreCase, value)) OnEditableSettingChanged(); }
    }

    public string FolderDateFormat
    {
        get => _folderDateFormat;
        set { if (SetProperty(ref _folderDateFormat, value)) OnEditableSettingChanged(); }
    }

    public DateSourceMode DateSource
    {
        get => _dateSource;
        set { if (SetProperty(ref _dateSource, value)) OnEditableSettingChanged(); }
    }

    public bool ConvertUtcFilenameToLocalTime
    {
        get => _convertUtcFilenameToLocalTime;
        set { if (SetProperty(ref _convertUtcFilenameToLocalTime, value)) OnEditableSettingChanged(); }
    }

    public DuplicateFilePolicy DuplicatePolicy
    {
        get => _duplicatePolicy;
        set { if (SetProperty(ref _duplicatePolicy, value)) OnEditableSettingChanged(); }
    }

    public bool ShowNotifications
    {
        get => _showNotifications;
        set { if (SetProperty(ref _showNotifications, value)) OnEditableSettingChanged(); }
    }

    public bool ScanWatchFolderOnStartup
    {
        get => _scanWatchFolderOnStartup;
        set { if (SetProperty(ref _scanWatchFolderOnStartup, value)) OnEditableSettingChanged(); }
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set { if (SetProperty(ref _minimizeToTrayOnClose, value)) OnEditableSettingChanged(); }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set { if (SetProperty(ref _startWithWindows, value)) UpdateHasUnsavedChanges(); }
    }

    public string RegexValidationMessage
    {
        get => _regexValidationMessage;
        private set => SetProperty(ref _regexValidationMessage, value);
    }

    public bool IsRegexValid
    {
        get => _isRegexValid;
        private set
        {
            if (SetProperty(ref _isRegexValid, value))
            {
                OnPropertyChanged(nameof(CanSaveSettings));
            }
        }
    }

    public string FolderFormatPreview
    {
        get => _folderFormatPreview;
        private set => SetProperty(ref _folderFormatPreview, value);
    }

    public bool IsFolderFormatValid
    {
        get => _isFolderFormatValid;
        private set
        {
            if (SetProperty(ref _isFolderFormatValid, value))
            {
                OnPropertyChanged(nameof(CanSaveSettings));
            }
        }
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        private set
        {
            if (SetProperty(ref _hasUnsavedChanges, value))
            {
                OnPropertyChanged(nameof(CanSaveSettings));
            }
        }
    }

    public bool CanSaveSettings => IsRegexValid && IsFolderFormatValid;

    // Regex tester properties
    public string TestFileName
    {
        get => _testFileName;
        set
        {
            if (SetProperty(ref _testFileName, value))
            {
                EvaluateTestFileName();
            }
        }
    }

    public bool TestIsMatch
    {
        get => _testIsMatch;
        private set => SetProperty(ref _testIsMatch, value);
    }

    public string TestResultHeadline
    {
        get => _testResultHeadline;
        private set => SetProperty(ref _testResultHeadline, value);
    }

    public string TestMatchedPattern
    {
        get => _testMatchedPattern;
        private set => SetProperty(ref _testMatchedPattern, value);
    }

    public string TestExtractedDate
    {
        get => _testExtractedDate;
        private set => SetProperty(ref _testExtractedDate, value);
    }

    public string TestDestinationPreview
    {
        get => _testDestinationPreview;
        private set => SetProperty(ref _testDestinationPreview, value);
    }

    public string TestScanSummary
    {
        get => _testScanSummary;
        private set => SetProperty(ref _testScanSummary, value);
    }

    public AppSettings BuildDraftSettings() => new()
    {
        WatchFolder = WatchFolder.Trim(),
        DestinationFolder = DestinationFolder.Trim(),
        RegexPatternsText = RegexPatternsText,
        RegexIgnoreCase = RegexIgnoreCase,
        FolderDateFormat = string.IsNullOrWhiteSpace(FolderDateFormat) ? "yyyy-MM" : FolderDateFormat.Trim(),
        DateSource = DateSource,
        ConvertUtcFilenameToLocalTime = ConvertUtcFilenameToLocalTime,
        DuplicatePolicy = DuplicatePolicy,
        ShowNotifications = ShowNotifications,
        ScanWatchFolderOnStartup = ScanWatchFolderOnStartup,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        MonitoringEnabled = _savedSettings.MonitoringEnabled
    };

    public void CommitSavedSettings(AppSettings committed, bool autoStartEnabled)
    {
        _savedSettings = committed.Clone();
        _startWithWindows = autoStartEnabled;
        OnPropertyChanged(nameof(StartWithWindows));
        OnPropertyChanged(nameof(ActiveWatchFolder));
        OnPropertyChanged(nameof(ActiveDestinationFolder));
        UpdateHasUnsavedChanges();
    }

    public void SyncAutoStartFromOutside(bool enabled)
    {
        _startWithWindows = enabled;
        OnPropertyChanged(nameof(StartWithWindows));
        UpdateHasUnsavedChanges();
    }

    public void DiscardUnsavedChanges()
    {
        LoadEditableFieldsFrom(_savedSettings);
        _startWithWindows = StartupManager.IsAutoStartEnabled();
        OnPropertyChanged(nameof(StartWithWindows));
        RecalculateValidationAndTest();
    }

    public void ResetRegexToDefault()
    {
        RegexPatternsText = AppSettings.DefaultRegexPatternsText;
        RegexIgnoreCase = true;
    }

    public void ResetWatchFolderToDefault()
    {
        WatchFolder = KnownFoldersHelper.GetDefaultDownloadsFolder();
    }

    public void AddHistoryRecord(OrganizeRecord record)
    {
        HistoryItems.Insert(0, new HistoryItemViewModel(record));
        while (HistoryItems.Count > 300)
        {
            HistoryItems.RemoveAt(HistoryItems.Count - 1);
        }
        NotifyHistoryStatsChanged();
    }

    public void NotifyHistoryStatsChanged()
    {
        OnPropertyChanged(nameof(MovedCount));
        OnPropertyChanged(nameof(LastProcessedText));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(IsHistoryEmpty));
    }

    public void RunDryScanOnWatchFolder()
    {
        TestScanResults.Clear();
        var draft = BuildDraftSettings();
        if (string.IsNullOrWhiteSpace(draft.WatchFolder) || !Directory.Exists(draft.WatchFolder))
        {
            TestScanSummary = "監視フォルダが存在しないためスキャンできません。";
            return;
        }

        var matcher = new PhotoMatcher(draft);
        if (!matcher.HasValidPatterns)
        {
            TestScanSummary = "正規表現にエラーがあるためスキャンできません。";
            return;
        }

        int matched = 0;
        int total = 0;

        try
        {
            foreach (string file in Directory.EnumerateFiles(draft.WatchFolder, "*", SearchOption.TopDirectoryOnly))
            {
                total++;
                DateTime ts;
                try { ts = File.GetLastWriteTime(file); } catch { ts = DateTime.Now; }
                var eval = matcher.Evaluate(file, ts);
                if (eval.IsMatch)
                {
                    matched++;
                }

                TestScanResults.Add(new RegexScanPreviewItem(
                    FileName: eval.FileName,
                    IsMatch: eval.IsMatch,
                    StatusText: eval.IsMatch ? "対象" : "対象外",
                    TargetFolder: eval.IsMatch ? (eval.RelativeFolderPath ?? "-") : "-",
                    Note: eval.Note ?? string.Empty));
            }

            // Sort matched items first
            var sorted = TestScanResults
                .OrderByDescending(x => x.IsMatch)
                .ThenBy(x => x.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            TestScanResults.Clear();
            foreach (var item in sorted)
            {
                TestScanResults.Add(item);
            }

            TestScanSummary = $"全 {total} ファイル中、{matched} 件がXRift写真として検出されました（実際の移動は行っていません）。";
        }
        catch (Exception ex)
        {
            TestScanSummary = $"スキャンに失敗しました: {ex.Message}";
        }
    }

    private void LoadEditableFieldsFrom(AppSettings s)
    {
        _watchFolder = s.WatchFolder;
        _destinationFolder = s.DestinationFolder;
        _regexPatternsText = s.RegexPatternsText;
        _regexIgnoreCase = s.RegexIgnoreCase;
        _folderDateFormat = s.FolderDateFormat;
        _dateSource = s.DateSource;
        _convertUtcFilenameToLocalTime = s.ConvertUtcFilenameToLocalTime;
        _duplicatePolicy = s.DuplicatePolicy;
        _showNotifications = s.ShowNotifications;
        _scanWatchFolderOnStartup = s.ScanWatchFolderOnStartup;
        _minimizeToTrayOnClose = s.MinimizeToTrayOnClose;

        OnPropertyChanged(nameof(WatchFolder));
        OnPropertyChanged(nameof(DestinationFolder));
        OnPropertyChanged(nameof(RegexPatternsText));
        OnPropertyChanged(nameof(RegexIgnoreCase));
        OnPropertyChanged(nameof(FolderDateFormat));
        OnPropertyChanged(nameof(DateSource));
        OnPropertyChanged(nameof(ConvertUtcFilenameToLocalTime));
        OnPropertyChanged(nameof(DuplicatePolicy));
        OnPropertyChanged(nameof(ShowNotifications));
        OnPropertyChanged(nameof(ScanWatchFolderOnStartup));
        OnPropertyChanged(nameof(MinimizeToTrayOnClose));
    }

    private void OnEditableSettingChanged()
    {
        RecalculateValidationAndTest();
        UpdateHasUnsavedChanges();
    }

    private void RecalculateValidationAndTest()
    {
        var regexErrors = PhotoMatcher.ValidatePatterns(_regexPatternsText, _regexIgnoreCase);
        if (regexErrors.Count == 0)
        {
            int activeCount = _regexPatternsText
                .Replace("\r\n", "\n")
                .Split('\n')
                .Count(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'));
            IsRegexValid = true;
            RegexValidationMessage = $"有効な正規表現パターン: {activeCount} 件";
        }
        else
        {
            IsRegexValid = false;
            var first = regexErrors[0];
            RegexValidationMessage = $"行 {first.LineNumber}: {first.ErrorMessage}";
        }

        string? formatError = PhotoMatcher.ValidateFolderDateFormat(_folderDateFormat);
        if (formatError is null)
        {
            IsFolderFormatValid = true;
            string sampleSubfolder = PhotoMatcher.FormatRelativeFolderPath(DateTime.Now, _folderDateFormat);
            string baseDest = string.IsNullOrWhiteSpace(_destinationFolder) ? @"C:\Pictures\XRift" : _destinationFolder.Trim();
            FolderFormatPreview = $"例: {Path.Combine(baseDest, sampleSubfolder)}";
        }
        else
        {
            IsFolderFormatValid = false;
            FolderFormatPreview = formatError;
        }

        EvaluateTestFileName();
    }

    private void EvaluateTestFileName()
    {
        var draft = BuildDraftSettings();
        var matcher = new PhotoMatcher(draft);
        if (!matcher.HasValidPatterns)
        {
            TestIsMatch = false;
            TestResultHeadline = "正規表現エラーのため評価できません";
            TestMatchedPattern = "-";
            TestExtractedDate = "-";
            TestDestinationPreview = "-";
            return;
        }

        var eval = matcher.Evaluate(_testFileName, DateTime.Now);
        TestIsMatch = eval.IsMatch;
        if (eval.IsMatch)
        {
            TestResultHeadline = "対象（XRift写真として自動整理されます）";
            TestMatchedPattern = eval.MatchedPattern ?? "-";
            TestExtractedDate = eval.ExtractedDate is not null
                ? $"{eval.ExtractedDate.Value:yyyy-MM-dd HH:mm:ss}  ({eval.Note})"
                : "-";
            string baseDest = string.IsNullOrWhiteSpace(draft.DestinationFolder)
                ? "(保存先フォルダ未設定)"
                : draft.DestinationFolder;
            TestDestinationPreview = Path.Combine(baseDest, eval.RelativeFolderPath ?? string.Empty, eval.FileName);
        }
        else
        {
            TestResultHeadline = $"対象外（{eval.Note ?? "正規表現に一致しません"}）";
            TestMatchedPattern = "-";
            TestExtractedDate = "-";
            TestDestinationPreview = "移動されません";
        }
    }

    private void UpdateHasUnsavedChanges()
    {
        bool currentAutoStart = StartupManager.IsAutoStartEnabled();
        HasUnsavedChanges =
            !string.Equals(_watchFolder.Trim(), _savedSettings.WatchFolder, StringComparison.Ordinal) ||
            !string.Equals(_destinationFolder.Trim(), _savedSettings.DestinationFolder, StringComparison.Ordinal) ||
            !string.Equals(_regexPatternsText, _savedSettings.RegexPatternsText, StringComparison.Ordinal) ||
            _regexIgnoreCase != _savedSettings.RegexIgnoreCase ||
            !string.Equals(_folderDateFormat.Trim(), _savedSettings.FolderDateFormat, StringComparison.Ordinal) ||
            _dateSource != _savedSettings.DateSource ||
            _convertUtcFilenameToLocalTime != _savedSettings.ConvertUtcFilenameToLocalTime ||
            _duplicatePolicy != _savedSettings.DuplicatePolicy ||
            _showNotifications != _savedSettings.ShowNotifications ||
            _scanWatchFolderOnStartup != _savedSettings.ScanWatchFolderOnStartup ||
            _minimizeToTrayOnClose != _savedSettings.MinimizeToTrayOnClose ||
            _startWithWindows != currentAutoStart;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
