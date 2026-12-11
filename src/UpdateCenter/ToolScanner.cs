using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32;
using UpdateCenter.Sources;

namespace UpdateCenter;

public sealed record ToolFile(string Name, string Path, string Folder);

public sealed record InstalledApp(string Name, string Location);

public sealed record ToolInfo(
    string Name,
    string Path,
    string Folder,
    string Kind,
    string? InstalledBy,
    string? ProductName,
    string? ProductVersion,
    long? SizeBytes);

public sealed record WingetMatch(string Id, string Name, string? Version, bool Installed);

public static class ToolKinds
{
    public const string Managed = "managed";
    public const string Installer = "installer";
    public const string Unmanaged = "unmanaged";
}

public sealed class ToolScanner(PackageCatalog catalog, SettingsStore settings, ILogger<ToolScanner> logger)
{
    private static readonly TimeSpan LookupLifetime = TimeSpan.FromHours(6);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Task<WingetMatch?> Lookup)> _lookups = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lookupSlots = new(3);

    public IReadOnlyList<ToolInfo> Scan()
    {
        var files = ListFiles(PathReader.ReadAll());
        var packages = catalog.Snapshot().SelectMany(r => r.Packages).ToList();
        var ignored = settings.Current.IgnoredTools;
        return Classify(files, packages, InstalledApps(), ignored, SkippedFolders(), InstallerRoots())
            .Where(t => t.Kind != ToolKinds.Managed)
            .Select(Describe)
            .ToList();
    }

    public WingetMatch? CachedLookup(string name) =>
        _lookups.TryGetValue(LookupKey(name), out var entry) && entry.Lookup.IsCompletedSuccessfully && DateTimeOffset.Now - entry.At < LookupLifetime
            ? WithInstalled(entry.Lookup.Result)
            : null;

    public bool IsLookedUp(string name) =>
        _lookups.TryGetValue(LookupKey(name), out var entry) && entry.Lookup.IsCompletedSuccessfully && DateTimeOffset.Now - entry.At < LookupLifetime;

    public async Task<WingetMatch?> LookupAsync(string name)
    {
        var key = LookupKey(name);
        var entry = _lookups.AddOrUpdate(key,
            _ => (DateTimeOffset.Now, RunLookupAsync(key)),
            (_, old) => old.Lookup.IsFaulted || DateTimeOffset.Now - old.At >= LookupLifetime ? (DateTimeOffset.Now, RunLookupAsync(key)) : old);
        return WithInstalled(await entry.Lookup);
    }

    // The search result is kept for hours, but an install from the Tools page must show up right away.
    private WingetMatch? WithInstalled(WingetMatch? match) =>
        match is null ? null : match with { Installed = catalog.FindPackage("winget", match.Id) is not null };

    // Exe-style names only; anything else could not be a winget command anyway.
    public static string LookupKey(string fileName) => System.IO.Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();

    private async Task<WingetMatch?> RunLookupAsync(string command)
    {
        await _lookupSlots.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var byCommand = await ProcessRunner.RunAsync(new CommandSpec("winget",
                ["search", "--command", command, "--source", "winget", "--accept-source-agreements", "--disable-interactivity"]), timeout.Token);
            var match = ParseSearch(byCommand.Output, command, byCommand: true);
            if (match is null)
            {
                var byName = await ProcessRunner.RunAsync(new CommandSpec("winget",
                    ["search", "--name", command, "--source", "winget", "--accept-source-agreements", "--disable-interactivity"]), timeout.Token);
                match = ParseSearch(byName.Output, command, byCommand: false);
            }
            return match;
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            logger.LogWarning(ex, "winget search for {Command} failed", command);
            return null;
        }
        finally
        {
            _lookupSlots.Release();
        }
    }

    // winget matches substrings ("rtk" finds "portkill"), so only an exact command or name counts.
    internal static WingetMatch? ParseSearch(string output, string command, bool byCommand)
    {
        foreach (var row in TableParser.Parse(output))
        {
            if (!row.TryGetValue("Id", out var id) || id.Length == 0 || id.Contains(' '))
            {
                continue;
            }
            var name = row.GetValueOrDefault("Name") ?? id;
            var exact = byCommand
                ? string.Equals(row.GetValueOrDefault("Match")?.Replace("Command:", "").Trim(), command, StringComparison.OrdinalIgnoreCase)
                : string.Equals(name, command, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(id.Split('.')[^1], command, StringComparison.OrdinalIgnoreCase);
            if (exact)
            {
                return new WingetMatch(id, name, row.GetValueOrDefault("Version"), false);
            }
        }
        return null;
    }

    internal static IReadOnlyList<ToolInfo> Classify(
        IReadOnlyList<ToolFile> files,
        IReadOnlyList<PackageInfo> packages,
        IReadOnlyList<InstalledApp> apps,
        IReadOnlyList<string> ignored,
        IReadOnlyList<string> skippedFolders,
        IReadOnlyList<string>? installerRoots = null)
    {
        installerRoots ??= [];
        var locations = packages.Where(p => !string.IsNullOrWhiteSpace(p.Location) && !PackageInsights.IsTooBroad(p.Location!))
            .Select(p => WithSlash(p.Location!)).ToList();
        var commands = packages.SelectMany(p => p.Commands ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ignoredNames = ignored.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appRoots = apps.Where(a => a.Location.Length > 3).Select(a => (a.Name, Root: WithSlash(a.Location)))
            .OrderByDescending(a => a.Root.Length).ToList();
        var skipped = skippedFolders.Select(WithSlash).ToList();

        var tools = new List<ToolInfo>();
        foreach (var file in files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var folder = WithSlash(file.Folder);
            if (ignoredNames.Contains(file.Name) || skipped.Any(s => folder.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (locations.Any(l => folder.StartsWith(l, StringComparison.OrdinalIgnoreCase))
                || commands.Contains(System.IO.Path.GetFileNameWithoutExtension(file.Name)))
            {
                tools.Add(new ToolInfo(file.Name, file.Path, file.Folder, ToolKinds.Managed, null, null, null, null));
                continue;
            }
            var installedBy = KnownOwner(folder)
                ?? appRoots.FirstOrDefault(a => folder.StartsWith(a.Root, StringComparison.OrdinalIgnoreCase)).Name
                ?? ProgramFilesOwner(folder, installerRoots);
            tools.Add(new ToolInfo(file.Name, file.Path, file.Folder, installedBy is null ? ToolKinds.Unmanaged : ToolKinds.Installer, installedBy, null, null, null));
        }
        return tools;
    }

    // Folders whose programs another tool installs: pip's Scripts folders and rustup's proxies in .cargo\bin.
    private static string? KnownOwner(string folder)
    {
        var trimmed = folder.TrimEnd('\\');
        if (trimmed.EndsWith(@"\Scripts", StringComparison.OrdinalIgnoreCase) && folder.Contains(@"\python", StringComparison.OrdinalIgnoreCase))
        {
            return "pip";
        }
        return trimmed.EndsWith(@"\.cargo\bin", StringComparison.OrdinalIgnoreCase) ? "rustup and cargo" : null;
    }

    // Only installers with administrator rights write under Program Files, even when they record no install folder.
    private static string? ProgramFilesOwner(string folder, IReadOnlyList<string> installerRoots)
    {
        foreach (var root in installerRoots.Where(r => r.Length > 0).Select(WithSlash))
        {
            if (folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                var first = folder[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                return first ?? System.IO.Path.GetFileName(root.TrimEnd('\\'));
            }
        }
        return null;
    }

    public static IReadOnlyList<string> InstallerRoots() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
    ];

    public static IReadOnlyList<ToolFile> ListFiles(IReadOnlyList<PathEntry> entries)
    {
        var extensions = PathExtensions();
        var files = new List<ToolFile>();
        foreach (var folder in entries.Where(e => e.Exists).Select(e => e.Expanded).DistinctBy(PathReader.Normalize))
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(folder)
                    .Where(f => extensions.Contains(System.IO.Path.GetExtension(f)))
                    .Select(f => new ToolFile(System.IO.Path.GetFileName(f), f, folder)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return files;
    }

    public static HashSet<string> PathExtensions() =>
        (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(e => e is not ".VBS" and not ".VBE" and not ".JS" and not ".JSE" and not ".WSF" and not ".WSH" and not ".MSC")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> SkippedFolders()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            System.IO.Path.Combine(local, "Microsoft", "WindowsApps"),
            System.IO.Path.Combine(local, "Microsoft", "WinGet", "Links"),
            System.IO.Path.Combine(local, "Microsoft", "WinGet", "Packages"),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
        ];
    }

    public static IReadOnlyList<InstalledApp> InstalledApps()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }
        var apps = new List<InstalledApp>();
        foreach (var (hive, path) in new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        })
        {
            using var root = hive.OpenSubKey(path);
            foreach (var name in root?.GetSubKeyNames() ?? [])
            {
                using var app = root!.OpenSubKey(name);
                if (app?.GetValue("DisplayName") is not string display)
                {
                    continue;
                }
                foreach (var folder in AppFolders(app.GetValue("InstallLocation") as string, app.GetValue("DisplayIcon") as string, app.GetValue("UninstallString") as string))
                {
                    apps.Add(new InstalledApp(display, folder));
                }
            }
        }
        return apps;
    }

    // Many installers leave InstallLocation empty; the icon and the uninstaller usually sit in the app's folder.
    // The folder above counts too, so Local\Kiri\app-1.2\kiri.exe also covers Local\Kiri\bin.
    internal static IEnumerable<string> AppFolders(string? installLocation, string? displayIcon, string? uninstallString)
    {
        var folders = new List<string>();
        if (Clean(installLocation) is { } location)
        {
            folders.Add(location);
        }
        foreach (var exe in new[] { ExePath(displayIcon), ExePath(uninstallString) })
        {
            if (exe is null || exe.Contains("msiexec", StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetDirectoryName(exe) is not { Length: > 3 } dir)
            {
                continue;
            }
            folders.Add(dir);
            if (System.IO.Path.GetDirectoryName(dir) is { Length: > 3 } parent && !PackageInsights.IsTooBroad(parent)
                && !InstallerRoots().Any(r => string.Equals(WithSlash(r), WithSlash(parent), StringComparison.OrdinalIgnoreCase))
                && !string.Equals(System.IO.Path.GetFileName(parent), "Programs", StringComparison.OrdinalIgnoreCase))
            {
                folders.Add(parent);
            }
        }
        return folders.Where(f => !PackageInsights.IsTooBroad(f) && !f.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        static string? Clean(string? value) => value?.Trim().Trim('"').Trim() is { Length: > 3 } v ? v : null;
    }

    internal static string? ExePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }
        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }
        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? text[..(exe + 4)] : text.Split(',')[0].Trim();
    }

    public string? RecycleRefusal(string path)
    {
        var folder = WithSlash(System.IO.Path.GetDirectoryName(path) ?? "");
        string[] protectedRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        ];
        if (protectedRoots.Where(r => r.Length > 0).Any(r => folder.StartsWith(WithSlash(r), StringComparison.OrdinalIgnoreCase)))
        {
            return "Files under Program Files or Windows belong to an installer; uninstall the program instead.";
        }
        var owner = catalog.Snapshot().SelectMany(r => r.Packages)
            .FirstOrDefault(p => p.Location is { Length: > 0 } l && !PackageInsights.IsTooBroad(l) && folder.StartsWith(WithSlash(l), StringComparison.OrdinalIgnoreCase));
        if (owner is not null)
        {
            return $"This file belongs to {owner.Name}; delete the package instead.";
        }
        if (IsRunning(path))
        {
            return $"{System.IO.Path.GetFileName(path)} is running. Close it first.";
        }
        if (!HasOtherCopy(path, ListFiles(PathReader.ReadAll())))
        {
            return $"No other copy of {System.IO.Path.GetFileNameWithoutExtension(path)} is on PATH, so moving this one would remove the command. Install the winget package first; if it is installed, it may own this very file.";
        }
        return null;
    }

    // App execution aliases in WindowsApps only launch the Store app, so they do not count as a replacement.
    internal static bool HasOtherCopy(string path, IReadOnlyList<ToolFile> onPath)
    {
        var command = System.IO.Path.GetFileNameWithoutExtension(path);
        var folder = WithSlash(System.IO.Path.GetDirectoryName(path) ?? "");
        return onPath.Any(f =>
            string.Equals(System.IO.Path.GetFileNameWithoutExtension(f.Name), command, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(WithSlash(f.Folder), folder, StringComparison.OrdinalIgnoreCase)
            && !f.Folder.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRunning(string path)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }
            }
        }
        return false;
    }

    private static ToolInfo Describe(ToolInfo tool)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(tool.Path);
            return tool with
            {
                ProductName = string.IsNullOrWhiteSpace(info.ProductName) ? null : info.ProductName.Trim(),
                ProductVersion = string.IsNullOrWhiteSpace(info.ProductVersion) ? null : info.ProductVersion.Trim(),
                SizeBytes = new FileInfo(tool.Path).Length,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return tool;
        }
    }

    private static string WithSlash(string path)
    {
        var full = path.Trim();
        return full.EndsWith('\\') ? full : full + '\\';
    }
}
