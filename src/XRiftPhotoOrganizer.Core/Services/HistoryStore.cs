using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using XRiftPhotoOrganizer.Core.Models;

namespace XRiftPhotoOrganizer.Core.Services;

public sealed class HistoryStore
{
    private const int MaxHistoryEntries = 300;
    private const long MaxLogBytes = 1024 * 1024; // 1 MB
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly string _historyFilePath;
    private readonly string _logFilePath;

    public HistoryStore(string? baseDirectory = null)
    {
        string dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? KnownFoldersHelper.GetDefaultAppDataDirectory()
            : baseDirectory;
        Directory.CreateDirectory(dir);
        _historyFilePath = Path.Combine(dir, "history.json");
        _logFilePath = Path.Combine(dir, "organizer.log");
    }

    public string LogFilePath => _logFilePath;
    public string HistoryFilePath => _historyFilePath;

    public List<OrganizeRecord> LoadHistory()
    {
        lock (_sync)
        {
            if (!File.Exists(_historyFilePath))
            {
                return new List<OrganizeRecord>();
            }

            try
            {
                string json = File.ReadAllText(_historyFilePath);
                return JsonSerializer.Deserialize<List<OrganizeRecord>>(json, JsonOptions)
                       ?? new List<OrganizeRecord>();
            }
            catch
            {
                return new List<OrganizeRecord>();
            }
        }
    }

    public void SaveHistory(IEnumerable<OrganizeRecord> records)
    {
        lock (_sync)
        {
            try
            {
                var trimmed = records.Take(MaxHistoryEntries).ToList();
                string json = JsonSerializer.Serialize(trimmed, JsonOptions);
                string tempPath = _historyFilePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _historyFilePath, overwrite: true);
            }
            catch
            {
                // Best-effort history persistence.
            }
        }
    }

    public void AppendLog(string message)
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_logFilePath) && new FileInfo(_logFilePath).Length > MaxLogBytes)
                {
                    string backupPath = _logFilePath + ".old";
                    File.Move(_logFilePath, backupPath, overwrite: true);
                }

                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
                bool isNewFile = !File.Exists(_logFilePath);
                if (isNewFile)
                {
                    File.WriteAllText(_logFilePath, line, Utf8WithBom);
                }
                else
                {
                    File.AppendAllText(_logFilePath, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }
            catch
            {
                // Best-effort file logging.
            }
        }
    }
}
