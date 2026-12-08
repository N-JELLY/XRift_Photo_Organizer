using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using XRiftPhotoOrganizer.App.ViewModels;
using MessageBox = System.Windows.MessageBox;

namespace XRiftPhotoOrganizer.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _allowRealClose;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }

    public event Action? ToggleMonitoringRequested;
    public event Action? SaveSettingsRequested;
    public event Action? OrganizeWatchFolderRequested;
    public event Action? OrganizeDestinationRootRequested;
    public event Action<HistoryItemViewModel>? UndoRecordRequested;
    public event Action? ClearHistoryRequested;
    public event Action? OpenLogRequested;
    public event Action? MinimizedToTray;

    public void ForceClose()
    {
        _allowRealClose = true;
        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowRealClose && _viewModel.SavedSettings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            MinimizedToTray?.Invoke();
        }
    }

    private void ToggleMonitoringButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleMonitoringRequested?.Invoke();
    }

    private void HideToTrayButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        MinimizedToTray?.Invoke();
    }

    private void OpenWatchFolderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderInExplorer(_viewModel.ActiveWatchFolder);
    }

    private void OpenDestFolderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFolderInExplorer(_viewModel.ActiveDestinationFolder);
    }

    private void OrganizeWatchNowButton_Click(object sender, RoutedEventArgs e)
    {
        OrganizeWatchFolderRequested?.Invoke();
    }

    private void OrganizeDestRootButton_Click(object sender, RoutedEventArgs e)
    {
        OrganizeDestinationRootRequested?.Invoke();
    }

    private void OpenLogButton_Click(object sender, RoutedEventArgs e)
    {
        OpenLogRequested?.Invoke();
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.HistoryItems.Count == 0) return;

        var result = MessageBox.Show(
            this,
            "表示されている履歴一覧をクリアしますか？（移動済みの写真ファイル自体は削除されません）",
            "履歴クリア",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            ClearHistoryRequested?.Invoke();
        }
    }

    private void OpenRecordFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: HistoryItemViewModel item })
        {
            string path = item.Record.DestinationPath;
            if (File.Exists(path))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                    {
                        UseShellExecute = true
                    });
                    return;
                }
                catch { }
            }

            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                OpenFolderInExplorer(dir);
            }
        }
    }

    private void UndoRecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: HistoryItemViewModel item })
        {
            UndoRecordRequested?.Invoke(item);
        }
    }

    private void BrowseWatchFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string? selected = PickFolder("監視フォルダ（ダウンロードフォルダ等）を選択", _viewModel.WatchFolder);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            _viewModel.WatchFolder = selected;
        }
    }

    private void ResetWatchFolderButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetWatchFolderToDefault();
    }

    private void BrowseDestFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string? selected = PickFolder("XRift写真の保存先フォルダを選択", _viewModel.DestinationFolder);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            _viewModel.DestinationFolder = selected;
        }
    }

    private void ResetRegexButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetRegexToDefault();
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsRequested?.Invoke();
    }

    private void DiscardSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.DiscardUnsavedChanges();
    }

    private void SampleFilenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string sample })
        {
            _viewModel.TestFileName = sample;
        }
    }

    private void DryScanWatchFolderButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.RunDryScanOnWatchFolder();
    }

    private string? PickFolder(string description, string initialPath)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };

        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
        {
            dialog.SelectedPath = initialPath;
        }

        return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
            ? dialog.SelectedPath
            : null;
    }

    private void OpenFolderInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!Directory.Exists(path))
        {
            MessageBox.Show(this, $"フォルダが見つかりません:\n{path}", "フォルダを開く", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"フォルダを開けませんでした: {ex.Message}", "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
