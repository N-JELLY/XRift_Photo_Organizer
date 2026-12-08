using System.Drawing;
using System.Windows.Forms;
using XRiftPhotoOrganizer.App.Resources;
using XRiftPhotoOrganizer.Core.Models;
using XRiftPhotoOrganizer.Core.Services;

namespace XRiftPhotoOrganizer.App.Services;

public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly ToolStripMenuItem _toggleMonitoringItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly Icon _runningIcon;
    private readonly Icon _pausedIcon;
    private readonly Icon _errorIcon;
    private readonly Icon _stoppedIcon;

    private readonly object _notifyLock = new();
    private readonly List<OrganizeRecord> _pendingNotifications = new();
    private System.Threading.Timer? _notificationBatchTimer;
    private bool _disposed;

    public TrayIconManager()
    {
        _runningIcon = AppIconGenerator.CreateTrayIcon(WatcherState.Running);
        _pausedIcon = AppIconGenerator.CreateTrayIcon(WatcherState.Paused);
        _errorIcon = AppIconGenerator.CreateTrayIcon(WatcherState.Error);
        _stoppedIcon = AppIconGenerator.CreateTrayIcon(WatcherState.Stopped);

        _contextMenu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem("ダッシュボード / 設定を開く");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenWindowRequested?.Invoke();

        _toggleMonitoringItem = new ToolStripMenuItem("監視を一時停止");
        _toggleMonitoringItem.Click += (_, _) => ToggleMonitoringRequested?.Invoke();

        var organizeNowItem = new ToolStripMenuItem("今すぐダウンロードフォルダを整理");
        organizeNowItem.Click += (_, _) => OrganizeWatchFolderRequested?.Invoke();

        var openDestItem = new ToolStripMenuItem("保存先フォルダを開く");
        openDestItem.Click += (_, _) => OpenDestinationFolderRequested?.Invoke();

        var openWatchItem = new ToolStripMenuItem("監視フォルダを開く");
        openWatchItem.Click += (_, _) => OpenWatchFolderRequested?.Invoke();

        _autoStartItem = new ToolStripMenuItem("Windows起動時に自動起動")
        {
            Checked = StartupManager.IsAutoStartEnabled(),
            CheckOnClick = false
        };
        _autoStartItem.Click += (_, _) => ToggleAutoStartRequested?.Invoke(!_autoStartItem.Checked);

        var exitItem = new ToolStripMenuItem("終了");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _contextMenu.Items.Add(openItem);
        _contextMenu.Items.Add(_toggleMonitoringItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(organizeNowItem);
        _contextMenu.Items.Add(openDestItem);
        _contextMenu.Items.Add(openWatchItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(_autoStartItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _stoppedIcon,
            Text = "XRift Photo Organizer",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenWindowRequested?.Invoke();
        _notifyIcon.BalloonTipClicked += (_, _) => OpenDestinationFolderRequested?.Invoke();
    }

    public event Action? OpenWindowRequested;
    public event Action? ToggleMonitoringRequested;
    public event Action? OrganizeWatchFolderRequested;
    public event Action? OpenDestinationFolderRequested;
    public event Action? OpenWatchFolderRequested;
    public event Action<bool>? ToggleAutoStartRequested;
    public event Action? ExitRequested;

    public void UpdateStatus(WatcherStatusInfo status, int organizedCount)
    {
        if (_disposed) return;

        _notifyIcon.Icon = status.State switch
        {
            WatcherState.Running => _runningIcon,
            WatcherState.Paused => _pausedIcon,
            WatcherState.Error => _errorIcon,
            _ => _stoppedIcon
        };

        _toggleMonitoringItem.Text = status.State == WatcherState.Running
            ? "監視を一時停止"
            : "監視を再開";

        string stateLabel = status.State switch
        {
            WatcherState.Running => "監視中",
            WatcherState.Paused => "一時停止中",
            WatcherState.Error => "エラー",
            _ => "停止中"
        };

        string tooltip = $"XRift Photo Organizer - {stateLabel} ({organizedCount}枚)";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void UpdateAutoStartChecked(bool enabled)
    {
        if (_disposed) return;
        _autoStartItem.Checked = enabled;
    }

    public void QueuePhotoOrganizedNotification(OrganizeRecord record)
    {
        if (_disposed || record.Status != OrganizeStatus.Moved) return;

        lock (_notifyLock)
        {
            _pendingNotifications.Add(record);
            _notificationBatchTimer?.Dispose();
            _notificationBatchTimer = new System.Threading.Timer(_ => FlushNotifications(), null, 1200, Timeout.Infinite);
        }
    }

    public void ShowInfoBalloon(string title, string message)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.ShowBalloonTip(3000, title, message, ToolTipIcon.Info);
        }
        catch
        {
            // Ignore balloon failures on locked desktops.
        }
    }

    private void FlushNotifications()
    {
        List<OrganizeRecord> batch;
        lock (_notifyLock)
        {
            if (_disposed || _pendingNotifications.Count == 0) return;
            batch = new List<OrganizeRecord>(_pendingNotifications);
            _pendingNotifications.Clear();
        }

        string title;
        string body;
        if (batch.Count == 1)
        {
            var r = batch[0];
            title = "XRift写真を整理しました";
            body = $"{r.FileName}\n→ {r.FolderLabel}";
        }
        else
        {
            var folders = batch.Select(x => x.FolderLabel).Distinct().Take(3);
            title = $"XRift写真を {batch.Count} 枚整理しました";
            body = $"格納先: {string.Join(", ", folders)}";
        }

        ShowInfoBalloon(title, body);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_notifyLock)
        {
            _notificationBatchTimer?.Dispose();
            _notificationBatchTimer = null;
            _pendingNotifications.Clear();
        }

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _runningIcon.Dispose();
        _pausedIcon.Dispose();
        _errorIcon.Dispose();
        _stoppedIcon.Dispose();
    }
}
