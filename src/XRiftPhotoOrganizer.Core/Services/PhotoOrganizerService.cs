using XRiftPhotoOrganizer.Core.Models;

namespace XRiftPhotoOrganizer.Core.Services;

public sealed class PhotoOrganizerService
{
    private readonly TimeZoneInfo _localTimeZone;
    private readonly TimeSpan _stabilityCheckInterval;
    private readonly int _maxReadyAttempts;
    private readonly SemaphoreSlim _moveLock = new(1, 1);

    public PhotoOrganizerService(
        TimeZoneInfo? localTimeZone = null,
        TimeSpan? stabilityCheckInterval = null,
        int maxReadyAttempts = 20)
    {
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
        _stabilityCheckInterval = stabilityCheckInterval ?? TimeSpan.FromMilliseconds(200);
        _maxReadyAttempts = Math.Max(1, maxReadyAttempts);
    }

    public async Task<OrganizeRecord?> OrganizeFileAsync(
        string sourceFilePath,
        AppSettings settings,
        bool waitForStability = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) ||
            string.IsNullOrWhiteSpace(settings.DestinationFolder))
        {
            return null;
        }

        var matcher = new PhotoMatcher(settings, _localTimeZone);
        var initialEval = matcher.Evaluate(sourceFilePath);
        if (!initialEval.IsMatch)
        {
            return null;
        }

        if (waitForStability)
        {
            bool ready = await WaitForFileReadyAsync(sourceFilePath, cancellationToken).ConfigureAwait(false);
            if (!ready)
            {
                if (!File.Exists(sourceFilePath))
                {
                    return null;
                }

                return new OrganizeRecord
                {
                    ProcessedAt = DateTime.Now,
                    FileName = initialEval.FileName,
                    SourcePath = sourceFilePath,
                    DestinationPath = string.Empty,
                    FolderLabel = initialEval.RelativeFolderPath ?? string.Empty,
                    Status = OrganizeStatus.Failed,
                    Message = "ファイルが使用中または書き込み中のため移動できませんでした。"
                };
            }
        }
        else if (!File.Exists(sourceFilePath))
        {
            return null;
        }

        DateTime fileTimestamp;
        try
        {
            fileTimestamp = File.GetLastWriteTime(sourceFilePath);
        }
        catch
        {
            fileTimestamp = DateTime.Now;
        }

        var evaluation = matcher.Evaluate(sourceFilePath, fileTimestamp);
        if (!evaluation.IsMatch || string.IsNullOrWhiteSpace(evaluation.RelativeFolderPath))
        {
            return null;
        }

        string targetDirectory = Path.Combine(settings.DestinationFolder, evaluation.RelativeFolderPath);
        string? sourceDirectory = Path.GetDirectoryName(sourceFilePath);
        if (!string.IsNullOrWhiteSpace(sourceDirectory) &&
            AreSameDirectory(sourceDirectory, targetDirectory))
        {
            return null;
        }

        await _moveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(sourceFilePath))
            {
                return null;
            }

            Directory.CreateDirectory(targetDirectory);

            string? destinationPath = ResolveDestinationPath(
                targetDirectory,
                evaluation.FileName,
                settings.DuplicatePolicy);

            if (destinationPath is null)
            {
                return new OrganizeRecord
                {
                    ProcessedAt = DateTime.Now,
                    FileName = evaluation.FileName,
                    SourcePath = sourceFilePath,
                    DestinationPath = Path.Combine(targetDirectory, evaluation.FileName),
                    FolderLabel = evaluation.RelativeFolderPath,
                    Status = OrganizeStatus.Skipped,
                    Message = "同名ファイルが既に存在するためスキップしました。"
                };
            }

            await MoveWithRetryAsync(sourceFilePath, destinationPath, cancellationToken).ConfigureAwait(false);

            string movedFileName = Path.GetFileName(destinationPath);
            bool wasRenamed = !string.Equals(movedFileName, evaluation.FileName, StringComparison.OrdinalIgnoreCase);

            return new OrganizeRecord
            {
                ProcessedAt = DateTime.Now,
                FileName = movedFileName,
                SourcePath = sourceFilePath,
                DestinationPath = destinationPath,
                FolderLabel = evaluation.RelativeFolderPath,
                Status = OrganizeStatus.Moved,
                Message = wasRenamed
                    ? $"重複回避のため連番を付けて {evaluation.RelativeFolderPath} へ移動しました。"
                    : $"{evaluation.RelativeFolderPath} へ移動しました。"
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new OrganizeRecord
            {
                ProcessedAt = DateTime.Now,
                FileName = evaluation.FileName,
                SourcePath = sourceFilePath,
                DestinationPath = Path.Combine(targetDirectory, evaluation.FileName),
                FolderLabel = evaluation.RelativeFolderPath,
                Status = OrganizeStatus.Failed,
                Message = $"移動に失敗しました: {ex.Message}"
            };
        }
        finally
        {
            _moveLock.Release();
        }
    }

    public IReadOnlyList<BatchPreviewItem> PreviewFolder(string folderPath, AppSettings settings)
    {
        var items = new List<BatchPreviewItem>();
        if (string.IsNullOrWhiteSpace(folderPath) ||
            string.IsNullOrWhiteSpace(settings.DestinationFolder) ||
            !Directory.Exists(folderPath))
        {
            return items;
        }

        var matcher = new PhotoMatcher(settings, _localTimeZone);
        if (!matcher.HasValidPatterns)
        {
            return items;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return items;
        }

        foreach (string file in files)
        {
            DateTime fileTimestamp;
            try
            {
                fileTimestamp = File.GetLastWriteTime(file);
            }
            catch
            {
                fileTimestamp = DateTime.Now;
            }

            var eval = matcher.Evaluate(file, fileTimestamp);
            if (!eval.IsMatch || string.IsNullOrWhiteSpace(eval.RelativeFolderPath) || eval.ExtractedDate is null)
            {
                continue;
            }

            string targetDirectory = Path.Combine(settings.DestinationFolder, eval.RelativeFolderPath);
            string? sourceDirectory = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(sourceDirectory) &&
                AreSameDirectory(sourceDirectory, targetDirectory))
            {
                continue;
            }

            string destPath = Path.Combine(targetDirectory, eval.FileName);
            items.Add(new BatchPreviewItem(
                SourcePath: file,
                FileName: eval.FileName,
                TargetFolderLabel: eval.RelativeFolderPath,
                DestinationPath: destPath,
                ExtractedDate: eval.ExtractedDate.Value));
        }

        items.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    public async Task<IReadOnlyList<OrganizeRecord>> OrganizeFolderAsync(
        string folderPath,
        AppSettings settings,
        IProgress<(int Done, int Total, string FileName)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var preview = PreviewFolder(folderPath, settings);
        var results = new List<OrganizeRecord>(preview.Count);
        int total = preview.Count;

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = preview[i];
            progress?.Report((i, total, item.FileName));

            var record = await OrganizeFileAsync(
                item.SourcePath,
                settings,
                waitForStability: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (record is not null)
            {
                results.Add(record);
            }
        }

        progress?.Report((total, total, string.Empty));
        return results;
    }

    public async Task<(bool Success, string Message)> UndoRecordAsync(
        OrganizeRecord record,
        CancellationToken cancellationToken = default)
    {
        if (record.Status != OrganizeStatus.Moved)
        {
            return (false, "移動済みのレコードのみ元に戻せます。");
        }

        if (string.IsNullOrWhiteSpace(record.DestinationPath) || string.IsNullOrWhiteSpace(record.SourcePath))
        {
            return (false, "元に戻すためのパス情報が不足しています。");
        }

        await _moveLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(record.DestinationPath))
            {
                return (false, "移動先ファイルが見つかりません（既に移動または削除された可能性があります）。");
            }

            if (File.Exists(record.SourcePath))
            {
                return (false, "元の場所に既に同名ファイルが存在するため、上書き防止のため中止しました。");
            }

            string? sourceDir = Path.GetDirectoryName(record.SourcePath);
            if (!string.IsNullOrWhiteSpace(sourceDir))
            {
                Directory.CreateDirectory(sourceDir);
            }

            await MoveWithRetryAsync(record.DestinationPath, record.SourcePath, cancellationToken).ConfigureAwait(false);
            record.Status = OrganizeStatus.Undone;
            record.Message = "元のフォルダへ戻しました。";
            return (true, "元のフォルダへ戻しました。");
        }
        catch (Exception ex)
        {
            return (false, $"元に戻せませんでした: {ex.Message}");
        }
        finally
        {
            _moveLock.Release();
        }
    }

    private async Task<bool> WaitForFileReadyAsync(string filePath, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < _maxReadyAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!File.Exists(filePath))
            {
                return false;
            }

            try
            {
                var info1 = new FileInfo(filePath);
                long size1 = info1.Length;
                if (size1 > 0 && CanOpenExclusively(filePath))
                {
                    await Task.Delay(_stabilityCheckInterval, cancellationToken).ConfigureAwait(false);

                    if (!File.Exists(filePath))
                    {
                        return false;
                    }

                    var info2 = new FileInfo(filePath);
                    if (info2.Length == size1 && CanOpenExclusively(filePath))
                    {
                        return true;
                    }
                }
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (IOException)
            {
                // Still locked by browser/OneDrive/AV; retry.
            }
            catch (UnauthorizedAccessException)
            {
                // Transient lock; retry.
            }

            int delayMs = attempt switch
            {
                < 4 => (int)Math.Max(50, _stabilityCheckInterval.TotalMilliseconds),
                < 10 => (int)Math.Max(100, _stabilityCheckInterval.TotalMilliseconds * 2),
                _ => (int)Math.Max(200, _stabilityCheckInterval.TotalMilliseconds * 4)
            };

            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }

    private static bool CanOpenExclusively(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return stream.Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task MoveWithRetryAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        const int maxRetries = 5;
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(sourcePath, destinationPath);
                return;
            }
            catch (IOException) when (attempt < maxRetries - 1)
            {
                await Task.Delay(250 * (attempt + 1), cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (attempt < maxRetries - 1)
            {
                await Task.Delay(250 * (attempt + 1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static string? ResolveDestinationPath(string targetDirectory, string fileName, DuplicateFilePolicy policy)
    {
        string candidate = Path.Combine(targetDirectory, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        if (policy == DuplicateFilePolicy.Skip)
        {
            return null;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i < 10000; i++)
        {
            string numbered = Path.Combine(targetDirectory, $"{stem} ({i}){ext}");
            if (!File.Exists(numbered))
            {
                return numbered;
            }
        }

        return Path.Combine(targetDirectory, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    private static bool AreSameDirectory(string pathA, string pathB)
    {
        string normalizedA = Path.GetFullPath(pathA)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedB = Path.GetFullPath(pathB)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normalizedA, normalizedB, StringComparison.OrdinalIgnoreCase);
    }
}
