using System.Text.Json;

namespace UpdateCenter;

public sealed record HistoryEntry(
    DateTimeOffset At,
    string Action,
    string Source,
    string? PackageId,
    string Title,
    string? FromVersion,
    string? ToVersion,
    bool Succeeded,
    int? ExitCode,
    IReadOnlyList<string> Log,
    bool RestartPending = false);

public sealed class HistoryStore
{
    public const int MaxEntries = 500;
    public const int MaxLogLines = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _gate = new();
    private List<HistoryEntry>? _entries;

    public HistoryStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UpdateCenter", "history.json"))
    {
    }

    public HistoryStore(string path) => _path = path;

    public string FilePath => _path;

    public IReadOnlyList<HistoryEntry> All()
    {
        lock (_gate)
        {
            return Load().AsEnumerable().Reverse().ToList();
        }
    }

    public void Add(HistoryEntry entry)
    {
        lock (_gate)
        {
            var entries = Load();
            entries.Add(entry with { Log = entry.Log.TakeLast(MaxLogLines).ToList() });
            if (entries.Count > MaxEntries)
            {
                entries.RemoveRange(0, entries.Count - MaxEntries);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(entries, Json));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private List<HistoryEntry> Load()
    {
        if (_entries is not null)
        {
            return _entries;
        }
        try
        {
            _entries = File.Exists(_path) ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(_path), Json) ?? [] : [];
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".corrupt", overwrite: true);
            _entries = [];
        }
        return _entries;
    }
}
