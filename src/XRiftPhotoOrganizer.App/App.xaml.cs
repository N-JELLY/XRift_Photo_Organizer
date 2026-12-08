using System.Diagnostics;
using System.IO;
using System.Windows;
using XRiftPhotoOrganizer.App.Services;
using XRiftPhotoOrganizer.App.ViewModels;
using XRiftPhotoOrganizer.App.Views;
using XRiftPhotoOrganizer.Core.Models;
using XRiftPhotoOrganizer.Core.Services;
using MessageBox = System.Windows.MessageBox;

namespace XRiftPhotoOrganizer.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\XRiftPhotoOrganizer_SingleInstance_v1";
    private const string ActivateEventName = @"Local\XRiftPhotoOrganizer_Activate_v1";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private ManualResetEventSlim? _shutdownSignal;
    private Thread? _activationListenerThread;

    private SettingsStore? _settingsStore;
    private HistoryStore? _historyStore;
    private PhotoOrganizerService? _organizerService;
    private FolderWatcherService? _watcherService;
    private TrayIconManager? _trayIconManager;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private bool _hasShownMinimizedHint;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single-instance check
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
                existingEvent.Set();
            }
            catch
            {
                // Existing instance may still be starting up or shutting down.
            }

            Shutdown(0);
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _shutdownSignal = new ManualResetEventSlim(false);
        StartActivationListener();

        bool startMinimized = e.Args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "-m", StringComparison.OrdinalIgnoreCase));

        string? customDataDir = null;
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (string.Equals(e.Args[i], "--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                customDataDir = e.Args[i + 1];
                break;
            }
        }

        _settingsStore = new SettingsStore(customDataDir);
        _historyStore = new HistoryStore(customDataDir);
        var (settings, isFirstRun) = _settingsStore.Load();
        if (isFirstRun)
        {
            _settingsStore.Save(settings);
        }

        var initialHistory = _historyStore.LoadHistory();
        _organizerService = new PhotoOrganizerService();
        _watcherService = new FolderWatcherService(_organizerService);
        _viewModel = new MainViewModel(settings, initialHistory);
        _trayIconManager = new TrayIconManager();

        WireEvents();

        // Start background folder watching immediately
        _watcherService.ApplySettings(settings);
        _trayIconManager.UpdateStatus(_watcherService.CurrentStatus, _viewModel.MovedCount);

        if (settings.ScanWatchFolderOnStartup && settings.MonitoringEnabled)
        {
            _ = RunSilentStartupScanAsync(settings);
        }

        if (!startMinimized || isFirstRun)
        {
            ShowMainWindow();
        }
        else
        {
            _historyStore.AppendLog("バックグラウンド（タスクトレイ常駐）で起動しました。");
        }
    }

    private void WireEvents()
    {
        if (_watcherService is null || _trayIconManager is null || _viewModel is null || _historyStore is null)
        {
            return;
        }

        _watcherService.StatusChanged += status =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _viewModel.WatcherStatus = status;
                _trayIconManager.UpdateStatus(status, _viewModel.MovedCount);
            });
        };

        _watcherService.LogMessage += msg =>
        {
            _historyStore.AppendLog(msg);
        };

        _watcherService.PhotoOrganized += record =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                RecordOrganizedItem(record, allowNotification: true);
            });
        };

        _trayIconManager.OpenWindowRequested += () => Dispatcher.BeginInvoke(ShowMainWindow);
        _trayIconManager.ToggleMonitoringRequested += () => Dispatcher.BeginInvoke(ToggleMonitoring);
        _trayIconManager.OrganizeWatchFolderRequested += () => Dispatcher.BeginInvoke(() =>
        {
            ShowMainWindow();
            _ = RunBatchOrganizeWithPreviewAsync(isDestinationRoot: false);
        });
        _trayIconManager.OpenDestinationFolderRequested += () => Dispatcher.BeginInvoke(() =>
            OpenFolderSafe(_viewModel.ActiveDestinationFolder));
        _trayIconManager.OpenWatchFolderRequested += () => Dispatcher.BeginInvoke(() =>
            OpenFolderSafe(_viewModel.ActiveWatchFolder));
        _trayIconManager.ToggleAutoStartRequested += enable => Dispatcher.BeginInvoke(() =>
            SetAutoStartFromTray(enable));
        _trayIconManager.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);
    }

    private void EnsureMainWindow()
    {
        if (_mainWindow is not null || _viewModel is null)
        {
            return;
        }

        _mainWindow = new MainWindow(_viewModel);
        _mainWindow.ToggleMonitoringRequested += ToggleMonitoring;
        _mainWindow.SaveSettingsRequested += SaveAndApplySettings;
        _mainWindow.OrganizeWatchFolderRequested += () => _ = RunBatchOrganizeWithPreviewAsync(isDestinationRoot: false);
        _mainWindow.OrganizeDestinationRootRequested += () => _ = RunBatchOrganizeWithPreviewAsync(isDestinationRoot: true);
        _mainWindow.UndoRecordRequested += item => _ = UndoRecordAsync(item);
        _mainWindow.ClearHistoryRequested += ClearHistory;
        _mainWindow.OpenLogRequested += OpenLogFile;
        _mainWindow.MinimizedToTray += () =>
        {
            if (!_hasShownMinimizedHint && _viewModel.SavedSettings.ShowNotifications)
            {
                _hasShownMinimizedHint = true;
                _trayIconManager?.ShowInfoBalloon(
                    "XRift Photo Organizer",
                    "タスクトレイでバックグラウンド常駐しています。アイコンをダブルクリックで再表示できます。");
            }
        };
        _mainWindow.Closed += (_, _) =>
        {
            bool shouldExit = !_isExiting && _viewModel is not null && !_viewModel.SavedSettings.MinimizeToTrayOnClose;
            _mainWindow = null;
            if (shouldExit)
            {
                ExitApplication();
            }
        };
    }

    private void ShowMainWindow()
    {
        EnsureMainWindow();
        if (_mainWindow is null) return;

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    private void ToggleMonitoring()
    {
        if (_watcherService is null || _viewModel is null || _settingsStore is null)
        {
            return;
        }

        var updated = _viewModel.SavedSettings.Clone();
        if (_watcherService.CurrentStatus.State == WatcherState.Running)
        {
            updated.MonitoringEnabled = false;
            _settingsStore.Save(updated);
            _viewModel.CommitSavedSettings(updated, StartupManager.IsAutoStartEnabled());
            _watcherService.Pause();
        }
        else
        {
            updated.MonitoringEnabled = true;
            _settingsStore.Save(updated);
            _viewModel.CommitSavedSettings(updated, StartupManager.IsAutoStartEnabled());
            _watcherService.ApplySettings(updated);
        }
    }

    private void SaveAndApplySettings()
    {
        if (_viewModel is null || _settingsStore is null || _watcherService is null || _trayIconManager is null)
        {
            return;
        }

        var draft = _viewModel.BuildDraftSettings();
        var regexErrors = PhotoMatcher.ValidatePatterns(draft.RegexPatternsText, draft.RegexIgnoreCase);
        if (regexErrors.Count > 0)
        {
            MessageBox.Show(
                _mainWindow,
                $"正規表現パターンにエラーがあります:\n行 {regexErrors[0].LineNumber}: {regexErrors[0].ErrorMessage}",
                "設定エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string? formatError = PhotoMatcher.ValidateFolderDateFormat(draft.FolderDateFormat);
        if (formatError is not null)
        {
            MessageBox.Show(
                _mainWindow,
                formatError,
                "設定エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(draft.WatchFolder) || string.IsNullOrWhiteSpace(draft.DestinationFolder))
        {
            MessageBox.Show(
                _mainWindow,
                "監視フォルダと保存先フォルダを両方指定してください。",
                "設定エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool desiredAutoStart = _viewModel.StartWithWindows;
        bool currentAutoStart = StartupManager.IsAutoStartEnabled();
        if (desiredAutoStart != currentAutoStart)
        {
            var (ok, err) = StartupManager.SetAutoStart(desiredAutoStart);
            if (!ok)
            {
                MessageBox.Show(
                    _mainWindow,
                    err ?? "自動起動の設定変更に失敗しました。",
                    "警告",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                desiredAutoStart = currentAutoStart;
            }
        }

        _settingsStore.Save(draft);
        _viewModel.CommitSavedSettings(draft, desiredAutoStart);
        _trayIconManager.UpdateAutoStartChecked(desiredAutoStart);
        _watcherService.ApplySettings(draft);

        MessageBox.Show(
            _mainWindow,
            "設定を保存して適用しました。",
            "設定保存",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void SetAutoStartFromTray(bool enable)
    {
        var (ok, err) = StartupManager.SetAutoStart(enable);
        if (!ok)
        {
            _trayIconManager?.ShowInfoBalloon("自動起動エラー", err ?? "自動起動の設定に失敗しました。");
            return;
        }

        _trayIconManager?.UpdateAutoStartChecked(enable);
        _viewModel?.SyncAutoStartFromOutside(enable);
        _historyStore?.AppendLog(enable ? "Windows自動起動を有効にしました。" : "Windows自動起動を無効にしました。");
    }

    private async Task RunBatchOrganizeWithPreviewAsync(bool isDestinationRoot)
    {
        if (_viewModel is null || _organizerService is null || _viewModel.IsBusy)
        {
            return;
        }

        var settings = _viewModel.SavedSettings.Clone();
        string sourceFolder = isDestinationRoot ? settings.DestinationFolder : settings.WatchFolder;
        string heading = isDestinationRoot
            ? "保存先フォルダ直下の未整理XRift写真を年月整理"
            : "ダウンロードフォルダ内のXRift写真を一括整理";

        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
        {
            MessageBox.Show(
                _mainWindow,
                $"対象フォルダが見つかりません:\n{sourceFolder}",
                "フォルダエラー",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var preview = _organizerService.PreviewFolder(sourceFolder, settings);
        if (preview.Count == 0)
        {
            MessageBox.Show(
                _mainWindow,
                $"対象フォルダ直下に未整理のXRift写真は見つかりませんでした。\n({sourceFolder})",
                "整理対象なし",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new BatchPreviewDialog(heading, sourceFolder, settings.DestinationFolder, preview);
        if (_mainWindow is not null && _mainWindow.IsVisible)
        {
            dialog.Owner = _mainWindow;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _viewModel.IsBusy = true;
        _viewModel.BusyMessage = $"整理中... (0/{preview.Count})";

        try
        {
            var progress = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                _viewModel.BusyMessage = p.Done < p.Total
                    ? $"整理中... ({p.Done + 1}/{p.Total})"
                    : "完了しました";
            });

            var results = await _organizerService.OrganizeFolderAsync(sourceFolder, settings, progress);
            int moved = 0;
            int skipped = 0;
            int failed = 0;

            foreach (var record in results)
            {
                RecordOrganizedItem(record, allowNotification: false);
                switch (record.Status)
                {
                    case OrganizeStatus.Moved: moved++; break;
                    case OrganizeStatus.Skipped: skipped++; break;
                    case OrganizeStatus.Failed: failed++; break;
                }
            }

            _historyStore?.AppendLog($"一括整理完了 ({sourceFolder}): 移動={moved}, スキップ={skipped}, 失敗={failed}");

            string summary = $"一括整理が完了しました。\n移動: {moved} 件";
            if (skipped > 0) summary += $"\nスキップ: {skipped} 件";
            if (failed > 0) summary += $"\n失敗: {failed} 件";

            MessageBox.Show(_mainWindow, summary, "一括整理完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(_mainWindow, $"一括整理中にエラーが発生しました:\n{ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _viewModel.IsBusy = false;
            _viewModel.BusyMessage = string.Empty;
        }
    }

    private async Task RunSilentStartupScanAsync(AppSettings settings)
    {
        if (_organizerService is null) return;
        try
        {
            await Task.Delay(1200).ConfigureAwait(false);
            var results = await _organizerService.OrganizeFolderAsync(settings.WatchFolder, settings).ConfigureAwait(false);
            if (results.Count > 0)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    foreach (var record in results)
                    {
                        RecordOrganizedItem(record, allowNotification: true);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            _historyStore?.AppendLog($"起動時スキャンでエラーが発生しました: {ex.Message}");
        }
    }

    private async Task UndoRecordAsync(HistoryItemViewModel item)
    {
        if (_organizerService is null || _viewModel is null || _historyStore is null)
        {
            return;
        }

        _watcherService?.SuppressPathTemporarily(item.Record.SourcePath, TimeSpan.FromSeconds(5));
        var (success, message) = await _organizerService.UndoRecordAsync(item.Record);
        if (success)
        {
            item.NotifyStatusUpdated();
            _viewModel.NotifyHistoryStatsChanged();
            _historyStore.SaveHistory(_viewModel.HistoryItems.Select(x => x.Record));
            _historyStore.AppendLog($"[Undone] {item.FileName} を元の場所 ({item.Record.SourcePath}) に戻しました。");
            if (_watcherService is not null)
            {
                _trayIconManager?.UpdateStatus(_watcherService.CurrentStatus, _viewModel.MovedCount);
            }
        }
        else
        {
            MessageBox.Show(_mainWindow, message, "元に戻せません", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearHistory()
    {
        if (_viewModel is null || _historyStore is null) return;
        _viewModel.HistoryItems.Clear();
        _viewModel.NotifyHistoryStatsChanged();
        _historyStore.SaveHistory(Array.Empty<OrganizeRecord>());
        if (_watcherService is not null)
        {
            _trayIconManager?.UpdateStatus(_watcherService.CurrentStatus, 0);
        }
    }

    private void RecordOrganizedItem(OrganizeRecord record, bool allowNotification)
    {
        if (_viewModel is null || _historyStore is null) return;

        _viewModel.AddHistoryRecord(record);
        _historyStore.SaveHistory(_viewModel.HistoryItems.Select(x => x.Record));

        if (_watcherService is not null)
        {
            _trayIconManager?.UpdateStatus(_watcherService.CurrentStatus, _viewModel.MovedCount);
        }

        if (allowNotification && _viewModel.SavedSettings.ShowNotifications && record.Status == OrganizeStatus.Moved)
        {
            _trayIconManager?.QueuePhotoOrganizedNotification(record);
        }
    }

    private void OpenLogFile()
    {
        if (_historyStore is null) return;

        try
        {
            if (!File.Exists(_historyStore.LogFilePath))
            {
                _historyStore.AppendLog("ログファイルを作成しました。");
            }

            Process.Start(new ProcessStartInfo(_historyStore.LogFilePath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(_mainWindow, $"ログファイルを開けませんでした: {ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenFolderSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            _trayIconManager?.ShowInfoBalloon("フォルダが見つかりません", path ?? "(未設定)");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void StartActivationListener()
    {
        if (_activateEvent is null || _shutdownSignal is null) return;

        var handles = new WaitHandle[] { _activateEvent, _shutdownSignal.WaitHandle };
        _activationListenerThread = new Thread(() =>
        {
            while (true)
            {
                int index = WaitHandle.WaitAny(handles);
                if (index == 1)
                {
                    break;
                }

                Dispatcher.BeginInvoke(ShowMainWindow);
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceActivationListener"
        };
        _activationListenerThread.Start();
    }

    private void ExitApplication()
    {
        if (_isExiting) return;
        _isExiting = true;
        _mainWindow?.ForceClose();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shutdownSignal?.Set();
        _watcherService?.Dispose();
        _trayIconManager?.Dispose();
        _activateEvent?.Dispose();
        _shutdownSignal?.Dispose();

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch { }
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
