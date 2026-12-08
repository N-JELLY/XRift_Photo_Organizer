using System.Globalization;
using System.Text.RegularExpressions;
using XRiftPhotoOrganizer.Core.Models;

namespace XRiftPhotoOrganizer.Core.Services;

public sealed class PhotoMatcher
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly HashSet<string> TemporaryDownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload",
        ".tmp",
        ".part",
        ".opdownload",
        ".partial",
        ".download"
    };

    // Example: xrift-photo-2026-12-08T15-10-58-529Z.png
    private static readonly Regex UtcIsoFilenameRegex = new(
        @"(?<y>\d{4})-(?<m>0[1-9]|1[0-2])-(?<d>0[1-9]|[12]\d|3[01])T(?<H>[01]\d|2[0-3])-(?<M>[0-5]\d)-(?<S>[0-5]\d)(?:-(?<ms>\d{1,3}))?Z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Example: XRift_TiltShift_20261021_162603_060.png
    private static readonly Regex CompactLocalFilenameRegex = new(
        @"(?<!\d)(?<y>(?:19|20)\d{2})(?<m>0[1-9]|1[0-2])(?<d>0[1-9]|[12]\d|3[01])[_-](?<H>[01]\d|2[0-3])(?<M>[0-5]\d)(?<S>[0-5]\d)(?!\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Generic fallback: YYYY-MM-DD or YYYY_MM_DD
    private static readonly Regex GenericDateFilenameRegex = new(
        @"(?<!\d)(?<y>(?:19|20)\d{2})[-_](?<m>0[1-9]|1[0-2])[-_](?<d>0[1-9]|[12]\d|3[01])(?!\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Generic fallback: YYYY-MM or YYYY_MM
    private static readonly Regex GenericYearMonthFilenameRegex = new(
        @"(?<!\d)(?<y>(?:19|20)\d{2})[-_](?<m>0[1-9]|1[0-2])(?!\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private readonly IReadOnlyList<(string Pattern, Regex Compiled)> _compiledPatterns;
    private readonly AppSettings _settings;
    private readonly TimeZoneInfo _localTimeZone;

    public PhotoMatcher(AppSettings settings, TimeZoneInfo? localTimeZone = null)
    {
        _settings = settings.Clone();
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
        _compiledPatterns = CompilePatterns(_settings.RegexPatternsText, _settings.RegexIgnoreCase, out var errors);
        ValidationErrors = errors;
    }

    public IReadOnlyList<RegexValidationError> ValidationErrors { get; }
    public bool HasValidPatterns => _compiledPatterns.Count > 0 && ValidationErrors.Count == 0;

    public static IReadOnlyList<RegexValidationError> ValidatePatterns(string patternsText, bool ignoreCase)
    {
        var compiled = CompilePatterns(patternsText, ignoreCase, out var errors);
        if (compiled.Count == 0 && errors.Count == 0)
        {
            errors.Add(new RegexValidationError(1, string.Empty, "有効な正規表現パターンを1つ以上入力してください。"));
        }
        return errors;
    }

    public static string? ValidateFolderDateFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return "フォルダ名フォーマットを入力してください（例: yyyy-MM）。";
        }

        string trimmed = format.Trim();
        if (trimmed.StartsWith('\\') || trimmed.StartsWith('/'))
        {
            return "先頭にパス区切り文字（\\ や /）は使用できません。";
        }

        try
        {
            string sample = FormatRelativeFolderPath(new DateTime(2026, 12, 9, 0, 10, 58), trimmed);
            if (string.IsNullOrWhiteSpace(sample))
            {
                return "有効なフォルダ名が生成されませんでした。";
            }

            if (!IsSafeRelativeFolderPath(sample))
            {
                return "フォルダ名に使用できない文字または不正なパス（.. 等）が含まれています。";
            }

            return null;
        }
        catch (FormatException ex)
        {
            return $"日時フォーマットが不正です: {ex.Message}";
        }
    }

    public MatchEvaluation Evaluate(string fileNameOrPath, DateTime? fallbackTimestamp = null)
    {
        string fileName = Path.GetFileName(fileNameOrPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new MatchEvaluation(false, string.Empty, null, null, false, false, null, "ファイル名が空です。");
        }

        string ext = Path.GetExtension(fileName);
        if (TemporaryDownloadExtensions.Contains(ext))
        {
            return new MatchEvaluation(false, fileName, null, null, false, false, null, "ダウンロード中の一時ファイルのため除外しました。");
        }

        string? matchedPattern = null;
        foreach (var (pattern, compiled) in _compiledPatterns)
        {
            try
            {
                if (compiled.IsMatch(fileName))
                {
                    matchedPattern = pattern;
                    break;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Ignore timed-out regex to protect background thread.
            }
        }

        if (matchedPattern is null)
        {
            return new MatchEvaluation(false, fileName, null, null, false, false, null, "正規表現に一致しません。");
        }

        DateTime resolvedDate;
        bool dateFromFilename = false;
        bool isUtcFilename = false;

        if (_settings.DateSource == DateSourceMode.FilenameFirst &&
            TryExtractDateFromFilename(fileName, _settings.ConvertUtcFilenameToLocalTime, _localTimeZone, out var parsedDate, out isUtcFilename))
        {
            resolvedDate = parsedDate;
            dateFromFilename = true;
        }
        else
        {
            resolvedDate = fallbackTimestamp ?? DateTime.Now;
        }

        string format = string.IsNullOrWhiteSpace(_settings.FolderDateFormat) ? "yyyy-MM" : _settings.FolderDateFormat.Trim();
        string relativeFolder = FormatRelativeFolderPath(resolvedDate, format);
        if (!IsSafeRelativeFolderPath(relativeFolder))
        {
            relativeFolder = resolvedDate.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        }

        string note = dateFromFilename
            ? (isUtcFilename
                ? (_settings.ConvertUtcFilenameToLocalTime ? "ファイル名(UTC→ローカル変換)" : "ファイル名(UTC)")
                : "ファイル名(ローカル時刻)")
            : "ファイル日時";

        return new MatchEvaluation(
            IsMatch: true,
            FileName: fileName,
            MatchedPattern: matchedPattern,
            ExtractedDate: resolvedDate,
            DateFromFilename: dateFromFilename,
            IsUtcFilename: isUtcFilename,
            RelativeFolderPath: relativeFolder,
            Note: note);
    }

    public static bool TryExtractDateFromFilename(
        string fileName,
        bool convertUtcToLocal,
        TimeZoneInfo localTimeZone,
        out DateTime extractedDate,
        out bool isUtc)
    {
        extractedDate = default;
        isUtc = false;

        // 1. UTC ISO format: 2026-12-08T15-10-58-529Z
        var utcMatch = UtcIsoFilenameRegex.Match(fileName);
        if (utcMatch.Success && TryBuildDateTime(utcMatch, includeTime: true, out var utcDt))
        {
            var dto = new DateTimeOffset(utcDt, TimeSpan.Zero);
            extractedDate = convertUtcToLocal
                ? TimeZoneInfo.ConvertTime(dto, localTimeZone).DateTime
                : dto.UtcDateTime;
            isUtc = true;
            return true;
        }

        // 2. Compact local timestamp: 20261021_162603
        var compactMatch = CompactLocalFilenameRegex.Match(fileName);
        if (compactMatch.Success && TryBuildDateTime(compactMatch, includeTime: true, out var compactDt))
        {
            extractedDate = compactDt;
            return true;
        }

        // 3. Generic YYYY-MM-DD / YYYY_MM_DD
        var genericDateMatch = GenericDateFilenameRegex.Match(fileName);
        if (genericDateMatch.Success && TryBuildDateTime(genericDateMatch, includeTime: false, out var genericDt))
        {
            extractedDate = genericDt;
            return true;
        }

        // 4. Generic YYYY-MM / YYYY_MM
        var ymMatch = GenericYearMonthFilenameRegex.Match(fileName);
        if (ymMatch.Success &&
            int.TryParse(ymMatch.Groups["y"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int y) &&
            int.TryParse(ymMatch.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int m))
        {
            extractedDate = new DateTime(y, m, 1);
            return true;
        }

        return false;
    }

    public static string FormatRelativeFolderPath(DateTime date, string format)
    {
        string trimmed = format.Trim();
        string[] rawSegments = trimmed.Split(new[] { '\\', '/' }, StringSplitOptions.None);
        var formattedSegments = new string[rawSegments.Length];

        for (int i = 0; i < rawSegments.Length; i++)
        {
            string seg = rawSegments[i].Trim();
            if (string.IsNullOrEmpty(seg) || seg is "." or "..")
            {
                formattedSegments[i] = seg;
                continue;
            }

            string effectiveFormat = seg.Length == 1 && "yMdHms".Contains(seg[0])
                ? "%" + seg
                : seg;

            formattedSegments[i] = date.ToString(effectiveFormat, CultureInfo.InvariantCulture).Trim();
        }

        return string.Join(Path.DirectorySeparatorChar, formattedSegments);
    }

    public static bool IsSafeRelativeFolderPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        if (Path.IsPathRooted(relativePath))
        {
            return false;
        }

        char[] invalidFileChars = Path.GetInvalidFileNameChars();
        string[] segments = relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.None);
        foreach (string segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment) || segment is "." or "..")
            {
                return false;
            }

            if (segment.IndexOfAny(invalidFileChars) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryBuildDateTime(Match match, bool includeTime, out DateTime result)
    {
        result = default;
        if (!int.TryParse(match.Groups["y"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int y) ||
            !int.TryParse(match.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int m) ||
            !int.TryParse(match.Groups["d"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int d))
        {
            return false;
        }

        int hour = 0, minute = 0, second = 0, ms = 0;
        if (includeTime)
        {
            if (!int.TryParse(match.Groups["H"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out hour) ||
                !int.TryParse(match.Groups["M"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minute) ||
                !int.TryParse(match.Groups["S"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out second))
            {
                return false;
            }

            if (match.Groups["ms"].Success &&
                int.TryParse(match.Groups["ms"].Value.PadRight(3, '0')[..3], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedMs))
            {
                ms = parsedMs;
            }
        }

        if (y < 1970 || y > 2100 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
        {
            return false;
        }

        result = new DateTime(y, m, d, hour, minute, second, ms);
        return true;
    }

    private static List<(string Pattern, Regex Compiled)> CompilePatterns(
        string? patternsText,
        bool ignoreCase,
        out List<RegexValidationError> errors)
    {
        var compiled = new List<(string, Regex)>();
        errors = new List<RegexValidationError>();

        if (string.IsNullOrWhiteSpace(patternsText))
        {
            return compiled;
        }

        var options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
        if (ignoreCase)
        {
            options |= RegexOptions.IgnoreCase;
        }

        string[] lines = patternsText.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            try
            {
                var regex = new Regex(trimmed, options, RegexTimeout);
                compiled.Add((trimmed, regex));
            }
            catch (ArgumentException ex)
            {
                errors.Add(new RegexValidationError(i + 1, trimmed, ex.Message));
            }
        }

        return compiled;
    }
}
