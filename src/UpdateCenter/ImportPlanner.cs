using UpdateCenter.Sources;

namespace UpdateCenter;

public sealed record ExportedPackage(string Source, string Id, string? Name, string? Version, bool Pinned = false, bool AutoUpdate = false);

public sealed record ExportFile(string Format, DateTimeOffset ExportedAt, IReadOnlyList<ExportedPackage> Packages);

public sealed record ImportItem(string Source, string Id, string Name, string? Version, string Status, string? InstalledVersion, bool Pinned, bool AutoUpdate);

public sealed record ImportChoice(string Source, string Id, string? Version, bool Pinned = false, bool AutoUpdate = false);

public sealed record ImportJob(string Source, IReadOnlyList<CommandSpec> Commands, IReadOnlyList<string> Ids);

public static class ImportStatus
{
    public const string Missing = "missing";
    public const string Same = "installed-same";
    public const string Different = "installed-different";
    public const string SourceUnavailable = "source-unavailable";
    public const string Invalid = "invalid";
}

public static class ImportPlanner
{
    public const string Format = "update-center/1";
    public const int MaxPackages = 2000;

    // Host names and folders stay out of the file; drivers belong to this PC's hardware.
    public static ExportFile Export(IReadOnlyList<SourceResult> results, AppSettings settings, DateTimeOffset now)
    {
        var auto = settings.AutoUpdate.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new ExportFile(Format, now, results
            .Where(r => r.Error is null && r.Source != "drivers")
            .SelectMany(r => r.Packages)
            .DistinctBy(p => (p.Source, p.Id.ToLowerInvariant()))
            .Select(p => new ExportedPackage(p.Source, p.Id, p.Name, p.Installed, p.Pinned, auto.Contains($"{p.Source}/{p.Id}")))
            .ToList());
    }

    public static IReadOnlyList<ImportItem> Classify(IReadOnlyList<ExportedPackage> exported, IReadOnlyList<SourceResult> results)
    {
        var loaded = results.Where(r => r.Error is null && r.Source != "drivers").ToDictionary(r => r.Source, StringComparer.OrdinalIgnoreCase);
        return exported
            .DistinctBy(p => (p.Source.ToLowerInvariant(), p.Id.ToLowerInvariant()))
            .Select(p =>
            {
                var name = string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name;
                if (!PackageIds.IsValid(p.Source, p.Id) || (p.Version is not null && !PackageIds.IsValidVersion(p.Version)))
                {
                    return new ImportItem(p.Source, p.Id, name, p.Version, ImportStatus.Invalid, null, p.Pinned, p.AutoUpdate);
                }
                if (!loaded.TryGetValue(p.Source, out var result))
                {
                    return new ImportItem(p.Source, p.Id, name, p.Version, ImportStatus.SourceUnavailable, null, p.Pinned, p.AutoUpdate);
                }
                var installed = result.Packages.FirstOrDefault(i => string.Equals(i.Id, p.Id, StringComparison.OrdinalIgnoreCase));
                var status = installed is null ? ImportStatus.Missing
                    : p.Version is null || Versions.SameVersion(installed.Installed, p.Version) ? ImportStatus.Same
                    : ImportStatus.Different;
                return new ImportItem(p.Source, p.Id, name, p.Version, status, installed?.Installed, p.Pinned, p.AutoUpdate);
            })
            .ToList();
    }

    // One job per source, the same way Update all does, so a failing source does not stop the others.
    public static IReadOnlyList<ImportJob> Plan(IReadOnlyList<ImportChoice> choices, IReadOnlyList<SourceResult> results,
        Func<string, IPackageSource?> findSource, bool exactVersions, bool restorePins)
    {
        var jobs = new List<ImportJob>();
        foreach (var group in choices.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase))
        {
            if (findSource(group.Key) is not { } source || source is DriverSource)
            {
                continue;
            }
            var exported = group.Select(c => new ExportedPackage(source.Name, c.Id, c.Id, c.Version, c.Pinned, c.AutoUpdate)).ToList();
            var missing = Classify(exported, results).Where(i => i.Status == ImportStatus.Missing).ToList();
            if (missing.Count == 0)
            {
                continue;
            }
            var commands = missing.Select(i => source.InstallCommand(i.Id, exactVersions ? i.Version : null)).ToList();
            if (restorePins && source.Name == "winget")
            {
                commands.AddRange(missing.Where(i => i.Pinned).Select(i => WingetSource.PinCommand(i.Id, true)));
            }
            jobs.Add(new ImportJob(source.Name, commands, missing.Select(i => i.Id).ToList()));
        }
        return jobs;
    }
}
