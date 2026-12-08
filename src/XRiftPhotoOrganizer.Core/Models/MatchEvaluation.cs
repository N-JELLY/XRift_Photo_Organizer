namespace XRiftPhotoOrganizer.Core.Models;

public sealed record MatchEvaluation(
    bool IsMatch,
    string FileName,
    string? MatchedPattern,
    DateTime? ExtractedDate,
    bool DateFromFilename,
    bool IsUtcFilename,
    string? RelativeFolderPath,
    string? Note = null);

public sealed record RegexValidationError(
    int LineNumber,
    string Pattern,
    string ErrorMessage);
