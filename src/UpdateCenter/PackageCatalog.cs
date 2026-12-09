using System.Collections.Concurrent;
using UpdateCenter.Sources;

namespace UpdateCenter;

public sealed class PackageCatalog(IEnumerable<IPackageSource> sources, ILogger<PackageCatalog> logger)
{
    private readonly ConcurrentDictionary<string, SourceResult> _results = new();

    public IReadOnlyList<IPackageSource> Sources { get; } = sources.ToList();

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
        SourceRefreshed?.Invoke(source.Name);
    }

    public PackageInfo? FindPackage(string sourceName, string id) =>
        _results.GetValueOrDefault(FindSource(sourceName)?.Name ?? "")?.Packages
            .FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<PackageInfo> Packages(string sourceName) =>
        _results.GetValueOrDefault(sourceName)?.Packages ?? [];
}
