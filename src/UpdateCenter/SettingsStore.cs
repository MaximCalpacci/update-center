using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter;

public sealed record AppSettings(
    bool Notifications = true,
    IReadOnlyList<string>? AutoUpdate = null,
    IReadOnlyList<string>? IgnoredTools = null,
    IReadOnlyList<string>? NotifiedUpdates = null,
    string? LastSeenVersion = null,
    bool AppUpdates = true,
    WindowPlacement? Window = null,
    bool StartWithWindows = true)
{
    public IReadOnlyList<string> AutoUpdate { get; init; } = AutoUpdate ?? [];
    public IReadOnlyList<string> IgnoredTools { get; init; } = IgnoredTools ?? [];
    public IReadOnlyList<string> NotifiedUpdates { get; init; } = NotifiedUpdates ?? [];
}

public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

public sealed record SettingsPatch(
    bool? Notifications = null,
    IReadOnlyList<string>? AutoUpdate = null,
    IReadOnlyList<string>? IgnoredTools = null,
    bool? AppUpdates = null,
    bool? StartWithWindows = null);

public sealed partial class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _gate = new();
    private AppSettings? _settings;

    public SettingsStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UpdateCenter", "settings.json"))
    {
    }

    public SettingsStore(string path) => _path = path;

    public string FilePath => _path;

    public event Action<AppSettings>? Changed;

    public AppSettings Current
    {
        get
        {
            lock (_gate)
            {
                return Load();
            }
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings next;
        lock (_gate)
        {
            next = change(Load());
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            File.Move(temp, _path, overwrite: true);
            _settings = next;
        }
        Changed?.Invoke(next);
        return next;
    }

    public AppSettings Apply(SettingsPatch patch) =>
        Update(s => s with
        {
            Notifications = patch.Notifications ?? s.Notifications,
            AppUpdates = patch.AppUpdates ?? s.AppUpdates,
            StartWithWindows = patch.StartWithWindows ?? s.StartWithWindows,
            AutoUpdate = patch.AutoUpdate is null ? s.AutoUpdate : Distinct(patch.AutoUpdate),
            IgnoredTools = patch.IgnoredTools is null ? s.IgnoredTools : patch.IgnoredTools.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        });

    public static string? Validate(SettingsPatch patch)
    {
        if (patch.AutoUpdate?.FirstOrDefault(k => !IsPackageKey(k)) is { } badKey)
        {
            return $"Not a package key: {badKey}";
        }
        if (patch.IgnoredTools?.FirstOrDefault(t => !ToolName().IsMatch(t)) is { } badTool)
        {
            return $"Not a tool name: {badTool}";
        }
        return null;
    }

    public static bool IsPackageKey(string key) => PackageKey().IsMatch(key);

    private static List<string> Distinct(IEnumerable<string> keys) => keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private AppSettings Load()
    {
        if (_settings is not null)
        {
            return _settings;
        }
        try
        {
            _settings = File.Exists(_path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new() : new();
        }
        catch (JsonException)
        {
            File.Copy(_path, _path + ".corrupt", overwrite: true);
            _settings = new();
        }
        return _settings;
    }

    [GeneratedRegex(@"^[a-z]+/[^\s]{1,200}$")]
    private static partial Regex PackageKey();

    [GeneratedRegex(@"^[^\\/:*?""<>|\s][^\\/:*?""<>|]{0,99}$")]
    private static partial Regex ToolName();
}
