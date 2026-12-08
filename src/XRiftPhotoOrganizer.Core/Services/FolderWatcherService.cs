using System.Collections.Concurrent;
using XRiftPhotoOrganizer.Core.Models;

namespace XRiftPhotoOrganizer.Core.Services;

public enum WatcherState
{
    Stopped = 0,
    Running = 1,
    Paused = 2,
    Error = 3
}

public sealed record WatcherStatusInfo(WatcherState State, string Message);

public sealed class FolderWatcherService : IDisposable
{
    private readonly PhotoOrganizerService _organizerService;
    private readonly TimeSpan _debounceDelay;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pendingDebounces = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _inFlightFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _suppressedPaths = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private AppSettings _currentSettings = new();
    private PhotoMatcher _matcher = new(new AppSettings());
    private CancellationTokenSource _lifecycleCts = new();
    private bool _disposed;

    public FolderWatcherService(
        PhotoOrganizerService organizerService,
        TimeSpan? debounceDelay = null)
    {
        _organizerService = organizerService;
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(350);
    }

    public WatcherStatusInfo CurrentStatus { get; private set; } = new(WatcherState.Stopped, "停止中");

    public event Action<OrganizeRecord>? PhotoOrganized;
    public event Action<WatcherStatusInfo>? StatusChanged;
    public event Action<string>? LogMessage;

    public void ApplySettings(AppSettings settings)
    {
        lock (_sync)
        {
            if (_disposed) return;

            _currentSettings = settings.Clone();
            _matcher = new PhotoMatcher(_currentSettings);
            StopWatcherInternal();

            if (!_currentSettings.MonitoringEnabled)
            {
                UpdateStatus(WatcherState.Paused, "監視は一時停止中です");
                EmitLog("設定を更新しました（監視一時停止中）。");
                return;
            }

            StartWatcherInternal();
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _currentSettings.MonitoringEnabled = false;
            StopWatcherInternal();
            UpdateStatus(WatcherState.Paused, "監視は一時停止中です");
            EmitLog("フォルダ監視を一時停止しました。");
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _currentSettings.MonitoringEnabled = true;
            StopWatcherInternal();
            StartWatcherInternal();
        }
    }

    public void SuppressPathTemporarily(string fullPath, TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        string normalized = Path.GetFullPath(fullPath);
        _suppressedPaths[normalized] = DateTime.UtcNow.Add(duration);
    }

    private void StartWatcherInternal()
    {
        if (string.IsNullOrWhiteSpace(_currentSettings.WatchFolder) ||
            !Directory.Exists(_currentSettings.WatchFolder))
        {
            UpdateStatus(WatcherState.Error, $"監視フォルダが見つかりません: {_currentSettings.WatchFolder}");
            EmitLog($"エラー: 監視フォルダが存在しません ({_currentSettings.WatchFolder})");
            return;
        }

        if (string.IsNullOrWhiteSpace(_currentSettings.DestinationFolder))
        {
            UpdateStatus(WatcherState.Error, "保存先フォルダが設定されていません。");
            EmitLog("エラー: 保存先フォルダが未設定です。");
            return;
        }

        if (!_matcher.HasValidPatterns)
        {
            UpdateStatus(WatcherState.Error, "有効な正規表現パターンが設定されていません。");
            EmitLog("エラー: 正規表現パターンが無効または空のため監視を開始できません。");
            return;
        }

        try
        {
            _lifecycleCts = new CancellationTokenSource();

            var watcher = new FileSystemWatcher(_currentSettings.WatchFolder)
            {
                IncludeSubdirectories = false,
                InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };

            watcher.Created += OnFileSystemEvent;
            watcher.Changed += OnFileSystemEvent;
            watcher.Renamed += OnFileSystemRenamed;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;

            _watcher = watcher;
            UpdateStatus(WatcherState.Running, $"監視中: {_currentSettings.WatchFolder}");
            EmitLog($"フォルダ監視を開始しました: {_currentSettings.WatchFolder} -> {_currentSettings.DestinationFolder}");
        }
        catch (Exception ex)
        {
            UpdateStatus(WatcherState.Error, $"監視の開始に失敗しました: {ex.Message}");
            EmitLog($"エラー: 監視開始に失敗しました - {ex.Message}");
        }
    }

    private void StopWatcherInternal()
    {
        if (_watcher is not null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnFileSystemEvent;
                _watcher.Changed -= OnFileSystemEvent;
                _watcher.Renamed -= OnFileSystemRenamed;
                _watcher.Error -= OnWatcherError;
                _watcher.Dispose();
            }
            catch
            {
                // Ignore cleanup errors.
            }
            _watcher = null;
        }

        try
        {
            _lifecycleCts.Cancel();
            _lifecycleCts.Dispose();
        }
        catch
        {
            // Ignore.
        }

        foreach (var kvp in _pendingDebounces)
        {
            if (_pendingDebounces.TryRemove(kvp.Key, out var cts))
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        ScheduleIfMatched(e.FullPath);
    }

    private void OnFileSystemRenamed(object sender, RenamedEventArgs e)
    {
        ScheduleIfMatched(e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        string errorText = e.GetException()?.Message ?? "不明なエラー";
        EmitLog($"警告: FileSystemWatcher でエラーが発生しました ({errorText})。再起動します...");
        UpdateStatus(WatcherState.Error, $"監視エラー（自動復旧中）: {errorText}");

        CancellationToken token;
        lock (_sync)
        {
            if (_disposed) return;
            token = _lifecycleCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, CancellationToken.None).ConfigureAwait(false);
                AppSettings snapshot;
                lock (_sync)
                {
                    if (_disposed || !_currentSettings.MonitoringEnabled) return;
                    StopWatcherInternal();
                    StartWatcherInternal();
                    snapshot = _currentSettings.Clone();
                }

                // Catch-up scan for any files missed during the buffer overflow / hiccup.
                var records = await _organizerService.OrganizeFolderAsync(snapshot.WatchFolder, snapshot).ConfigureAwait(false);
                foreach (var record in records)
                {
                    PhotoOrganized?.Invoke(record);
                }
            }
            catch (Exception ex)
            {
                EmitLog($"エラー: 監視の再起動に失敗しました - {ex.Message}");
            }
        });
    }

    private void ScheduleIfMatched(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        string normalizedPath = Path.GetFullPath(fullPath);
        if (_suppressedPaths.TryGetValue(normalizedPath, out DateTime suppressedUntil))
        {
            if (DateTime.UtcNow < suppressedUntil)
            {
                return;
            }
            _suppressedPaths.TryRemove(normalizedPath, out _);
        }

        PhotoMatcher matcher;
        AppSettings settingsSnapshot;
        CancellationToken lifecycleToken;
        lock (_sync)
        {
            if (_disposed || !_currentSettings.MonitoringEnabled)
            {
                return;
            }
            matcher = _matcher;
            settingsSnapshot = _currentSettings.Clone();
            lifecycleToken = _lifecycleCts.Token;
        }

        // Fast-path filter: ignore non-XRift files & temporary browser downloads immediately.
        var eval = matcher.Evaluate(fullPath);
        if (!eval.IsMatch)
        {
            return;
        }

        if (_inFlightFiles.ContainsKey(fullPath))
        {
            return;
        }

        CancellationTokenSource debounceCts;
        CancellationToken debounceToken;
        try
        {
            debounceCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleToken);
            debounceToken = debounceCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _pendingDebounces.AddOrUpdate(
            fullPath,
            debounceCts,
            (_, existing) =>
            {
                try { existing.Cancel(); } catch (ObjectDisposedException) { }
                return debounceCts;
            });

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_debounceDelay, debounceToken).ConfigureAwait(false);

                if (!_inFlightFiles.TryAdd(fullPath, 0))
                {
                    return;
                }

                try
                {
                    var record = await _organizerService.OrganizeFileAsync(
                        fullPath,
                        settingsSnapshot,
                        waitForStability: true,
                        cancellationToken: lifecycleToken).ConfigureAwait(false);

                    if (record is not null)
                    {
                        EmitLog($"[{record.Status}] {record.FileName} -> {record.FolderLabel} ({record.Message})");
                        PhotoOrganized?.Invoke(record);
                    }
                }
                finally
                {
                    _inFlightFiles.TryRemove(fullPath, out _);
                }
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer debounce event or stopped.
            }
            catch (ObjectDisposedException)
            {
                // Watcher was stopped/reconfigured concurrently.
            }
            catch (Exception ex)
            {
                EmitLog($"エラー: ファイル処理中に例外が発生しました ({Path.GetFileName(fullPath)}): {ex.Message}");
            }
            finally
            {
                if (_pendingDebounces.TryGetValue(fullPath, out var current) && ReferenceEquals(current, debounceCts))
                {
                    _pendingDebounces.TryRemove(fullPath, out _);
                }
                try { debounceCts.Dispose(); } catch { }
            }
        });
    }

    private void UpdateStatus(WatcherState state, string message)
    {
        var status = new WatcherStatusInfo(state, message);
        CurrentStatus = status;
        StatusChanged?.Invoke(status);
    }

    private void EmitLog(string message)
    {
        LogMessage?.Invoke(message);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            StopWatcherInternal();
            UpdateStatus(WatcherState.Stopped, "停止中");
        }
    }
}
