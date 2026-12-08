namespace XRiftPhotoOrganizer.Core.Models;

public enum OrganizeStatus
{
    Moved = 0,
    Skipped = 1,
    Undone = 2,
    Failed = 3
}

public sealed class OrganizeRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime ProcessedAt { get; set; } = DateTime.Now;
    public string FileName { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public string FolderLabel { get; set; } = string.Empty;
    public OrganizeStatus Status { get; set; } = OrganizeStatus.Moved;
    public string Message { get; set; } = string.Empty;
}

public sealed record BatchPreviewItem(
    string SourcePath,
    string FileName,
    string TargetFolderLabel,
    string DestinationPath,
    DateTime ExtractedDate);
