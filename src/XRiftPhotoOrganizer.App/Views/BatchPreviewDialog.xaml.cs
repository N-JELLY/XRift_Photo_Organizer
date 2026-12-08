using System.Windows;
using XRiftPhotoOrganizer.Core.Models;

namespace XRiftPhotoOrganizer.App.Views;

public partial class BatchPreviewDialog : Window
{
    public BatchPreviewDialog(
        string heading,
        string sourceFolder,
        string destinationFolder,
        IReadOnlyList<BatchPreviewItem> items)
    {
        InitializeComponent();

        TitleText.Text = heading;
        SubtitleText.Text = $"対象フォルダ: {sourceFolder}\n保存先ベース: {destinationFolder}";

        var groups = items
            .GroupBy(i => i.TargetFolderLabel)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key} ({g.Count()}件)");

        FolderSummaryText.Text = $"合計 {items.Count} 件のXRift写真を移動します: {string.Join(" / ", groups)}";
        ConfirmButton.Content = $"{items.Count} 件を移動する";
        PreviewGrid.ItemsSource = items;
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
