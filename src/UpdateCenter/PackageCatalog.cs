using System.Collections.Concurrent;
using UpdateCenter.Sources;

namespace UpdateCenter;

public sealed class PackageCatalog(IEnumerable<IPackageSource> sources, ILogger<PackageCatalog> logger)
{
    private readonly ConcurrentDictionary<string, SourceResult> _results = new();

    public IReadOnlyList<IPackageSource> Sources { get; } = sources.ToList();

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
        return Sources.Select(s => _results.GetValueOrDefault(s.Name) ?? new SourceResult(s.Name, [], "not loaded")).ToList();
    }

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
            _results[source.Name] = new SourceResult(source.Name, packages.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Listing {Source} failed", source.Name);
            _results[source.Name] = new SourceResult(source.Name, [], ex is System.ComponentModel.Win32Exception
                ? $"{source.Name} is not installed or not on PATH"
                : ex.Message);
        }
    }

    public PackageInfo? FindPackage(string sourceName, string id) =>
        _results.GetValueOrDefault(FindSource(sourceName)?.Name ?? "")?.Packages
            .FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<PackageInfo> Packages(string sourceName) =>
        _results.GetValueOrDefault(sourceName)?.Packages ?? [];
}
