using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UpdateCenter.Sources;

namespace UpdateCenter;

public sealed class PackageInsights
{
    private const int MaxFilesForSize = 200_000;

    private static readonly string[] SelfCritical = ["winget/Microsoft.AppInstaller", "winget/astral-sh.uv", "npm/npm", "npm/pnpm", "psmodule/PowerShellGet", "psmodule/PackageManagement"];
    private static readonly string[] SelfCriticalPrefixes = ["winget/OpenJS.NodeJS"];

    private readonly PackageCatalog _catalog;
    private readonly ILogger<PackageInsights> _logger;
    private readonly ConcurrentDictionary<string, Task<SourceDetails>> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long?> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<string>>>>> _dependencyIndex = new(StringComparer.OrdinalIgnoreCase);

    public PackageInsights(PackageCatalog catalog, ILogger<PackageInsights> logger)
    {
        _catalog = catalog;
        _logger = logger;
        catalog.SourceRefreshed += source =>
        {
            _dependencyIndex.TryRemove(source, out _);
            if (source == "drivers")
            {
                // Driver details carry the Windows Update offer, which can change while the installed version stays the same.
                foreach (var key in _metadata.Keys.Where(k => k.StartsWith("drivers/", StringComparison.OrdinalIgnoreCase)))
                {
                    _metadata.TryRemove(key, out _);
                }
            }
        };
    }

    public async Task<PackageDetails> DetailsAsync(IPackageSource source, PackageInfo package, CancellationToken ct)
    {
        var metadata = MetadataAsync(source, package);
        var index = DependencyIndex(source);
        var size = Task.Run(() => SizeOf(package.Location, package.Installed), ct);
        var running = Task.Run(() => RunningFrom(package.Location), ct);

        await Task.WhenAny(index, Task.Delay(TimeSpan.FromSeconds(3), ct));
        var usedByComplete = index.IsCompleted;
        IReadOnlyList<string> usedBy = [];
        if (usedByComplete)
        {
            var dependencies = await index;
            var key = Normalize(source.Name, package.Id);
            usedBy = dependencies
                .Where(d => !string.Equals(d.Key, package.Id, StringComparison.OrdinalIgnoreCase)
                    && d.Value.Any(dep => Normalize(source.Name, dep) == key))
                .Select(d => d.Key)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var commands = package.Commands ?? [];
        return new PackageDetails(
            source.Name,
            package.Id,
            package.Location,
            await size,
            IsOnPath(package.Location, commands),
            commands,
            await metadata,
            usedBy,
            usedByComplete,
            await running,
            ProtectedReason(source.Name, package),
            PendingRenames.For(PendingRenames.Read(), package.Location));
    }

    public void WarmUp()
    {
        foreach (var source in _catalog.Sources)
        {
            _ = DependencyIndex(source);
        }
    }

    public static string? ProtectedReason(string source, PackageInfo package)
    {
        if (source == "drivers")
        {
            return DriverSource.ProtectedReason(package);
        }
        var key = $"{source}/{package.Id}";
        if (SelfCritical.Contains(key, StringComparer.OrdinalIgnoreCase)
            || SelfCriticalPrefixes.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return $"Update Center uses {package.Name} to manage {source} packages.";
        }
        var major = Environment.Version.Major;
        string[] runtimeIds = [$"Microsoft.DotNet.Runtime.{major}", $"Microsoft.DotNet.AspNetCore.{major}", $"Microsoft.DotNet.SDK.{major}"];
        if (source == "winget" && runtimeIds.Contains(package.Id, StringComparer.OrdinalIgnoreCase))
        {
            return $"Update Center runs on .NET {major}.";
        }
        if (package.Location is { Length: > 0 } location)
        {
            var root = EnsureTrailingSlash(Path.GetFullPath(location));
            if (RuntimeEnvironment.GetRuntimeDirectory().StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return "Update Center runs on the .NET runtime in this folder.";
            }
            if (AppContext.BaseDirectory.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return "Update Center itself is installed in this folder.";
            }
        }
        return null;
    }

    public static IReadOnlyList<RunningProcess> RunningFrom(string? location)
    {
        if (string.IsNullOrWhiteSpace(location) || IsTooBroad(location))
        {
            return [];
        }
        var root = EnsureTrailingSlash(Path.GetFullPath(location));
        var running = new List<RunningProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        running.Add(new RunningProcess(process.Id, process.ProcessName, path));
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }
            }
        }
        return running;
    }

    internal static bool IsTooBroad(string location)
    {
        var full = EnsureTrailingSlash(Path.GetFullPath(location));
        string[] roots =
        [
            Path.GetPathRoot(full) ?? "",
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        ];
        return roots.Where(r => r.Length > 0).Any(r => string.Equals(EnsureTrailingSlash(r), full, StringComparison.OrdinalIgnoreCase));
    }

    internal static string Normalize(string source, string id) =>
        source is "pipx" or "uv"
            ? id.ToLowerInvariant().Replace('_', '-').Replace('.', '-')
            : id.ToLowerInvariant();

    private Task<SourceDetails> MetadataAsync(IPackageSource source, PackageInfo package) =>
        _metadata.GetOrAdd($"{source.Name}/{package.Id}/{package.Installed}", _ => SafeDetailsAsync(source, package));

    private async Task<SourceDetails> SafeDetailsAsync(IPackageSource source, PackageInfo package)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await source.DetailsAsync(package, timeout.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Details for {Source}/{Id} failed", source.Name, package.Id);
            _metadata.TryRemove($"{source.Name}/{package.Id}/{package.Installed}", out _);
            return SourceDetails.Empty;
        }
    }

    private Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> DependencyIndex(IPackageSource source) =>
        _dependencyIndex.GetOrAdd(source.Name, _ => new Lazy<Task<IReadOnlyDictionary<string, IReadOnlyList<string>>>>(() => BuildIndexAsync(source))).Value;

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> BuildIndexAsync(IPackageSource source)
    {
        var index = new ConcurrentDictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(_catalog.Packages(source.Name), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (package, _) =>
        {
            index[package.Id] = (await MetadataAsync(source, package)).Dependencies ?? [];
        });
        return index;
    }

    private long? SizeOf(string? location, string version)
    {
        if (string.IsNullOrWhiteSpace(location) || IsTooBroad(location) || !Directory.Exists(location))
        {
            return null;
        }
        return _sizes.GetOrAdd($"{location}|{version}", _ =>
        {
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                long total = 0;
                var count = 0;
                foreach (var file in new DirectoryInfo(location).EnumerateFiles("*", options))
                {
                    total += file.Length;
                    if (++count > MaxFilesForSize)
                    {
                        return null;
                    }
                }
                return total;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });
    }

    private static bool? IsOnPath(string? location, IReadOnlyList<string> commands)
    {
        var entries = new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .SelectMany(target => (Environment.GetEnvironmentVariable("Path", target) ?? "").Split(';'))
            .Select(e => Environment.ExpandEnvironmentVariables(e.Trim()))
            .Where(e => e.Length > 0)
            .Select(e => EnsureTrailingSlash(e))
            .ToList();

        if (location is { Length: > 0 } && !IsTooBroad(location))
        {
            var root = EnsureTrailingSlash(Path.GetFullPath(location));
            if (entries.Any(e => e.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        if (commands.Count > 0)
        {
            var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';').Prepend("");
            return commands.Any(c => entries.Any(e => extensions.Any(x => File.Exists(Path.Combine(e, c + x)))));
        }

        return location is null ? null : false;
    }

    private static string EnsureTrailingSlash(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
}
