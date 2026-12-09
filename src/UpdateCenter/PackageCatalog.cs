using System.Collections.Concurrent;
using System.Text.Json;
using UpdateCenter.Sources;

namespace UpdateCenter;

public sealed class PackageCatalog
{
    public static readonly string DefaultCachePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpdateCenter", "packages-cache.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, SourceResult> _results = new();
    private readonly ILogger<PackageCatalog> logger;
    private readonly string? _cachePath;
    private readonly Lock _saveGate = new();

    public PackageCatalog(IEnumerable<IPackageSource> sources, ILogger<PackageCatalog> logger, string? cachePath = null)
    {
        this.logger = logger;
        Sources = sources.ToList();
        _cachePath = cachePath;
        LoadCache();
    }

    public IReadOnlyList<IPackageSource> Sources { get; }

    public bool FromCache { get; private set; }

    public event Action<string>? SourceRefreshed;

    public IPackageSource? FindSource(string name) =>
        Sources.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<SourceResult>> GetAsync(bool refresh, CancellationToken ct)
    {
        if (refresh || _results.Count < Sources.Count)
        {
            await Task.WhenAll(Sources
                .Where(s => refresh || !_results.ContainsKey(s.Name))
                .Select(s => RefreshAsync(s.Name, ct)));
        }
        return Snapshot();
    }

    public IReadOnlyList<SourceResult> Snapshot() =>
        Sources.Select(s => _results.GetValueOrDefault(s.Name) ?? new SourceResult(s.Name, [], "not loaded", DateTimeOffset.MinValue)).ToList();

    public bool IsLoaded => _results.Count == Sources.Count;

    public async Task RefreshAsync(string sourceName, CancellationToken ct)
    {
        var source = FindSource(sourceName);
        if (source is null)
        {
            return;
        }

        try
        {
            var packages = await source.ListAsync(ct);
            var pending = PendingRenames.Read();
            _results[source.Name] = new SourceResult(source.Name, packages
                .Select(p => p with { RestartPending = PendingRenames.For(pending, p.Location).Count > 0 })
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList(), null, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Listing {Source} failed", source.Name);
            var notInstalled = ex is System.ComponentModel.Win32Exception;
            _results[source.Name] = new SourceResult(source.Name, [], notInstalled
                ? $"{source.Name} is not installed or not on PATH"
                : ex.Message, DateTimeOffset.Now, notInstalled);
        }
        SaveCache();
        SourceRefreshed?.Invoke(source.Name);
    }

    private void LoadCache()
    {
        if (_cachePath is null || !File.Exists(_cachePath))
        {
            return;
        }
        try
        {
            var cached = JsonSerializer.Deserialize<List<SourceResult>>(File.ReadAllText(_cachePath), Json) ?? [];
            foreach (var result in cached.Where(r => FindSource(r.Source) is not null))
            {
                _results[FindSource(result.Source)!.Name] = result;
            }
            FromCache = _results.Count > 0;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Ignoring the package cache at {Path}", _cachePath);
        }
    }

    private void SaveCache()
    {
        if (_cachePath is null)
        {
            return;
        }
        lock (_saveGate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                var temp = _cachePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_results.Values.ToList(), Json));
                File.Move(temp, _cachePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Saving the package cache to {Path} failed", _cachePath);
            }
        }
    }

    public PackageInfo? FindPackage(string sourceName, string id) =>
        _results.GetValueOrDefault(FindSource(sourceName)?.Name ?? "")?.Packages
            .FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<PackageInfo> Packages(string sourceName) =>
        _results.GetValueOrDefault(sourceName)?.Packages ?? [];
}
