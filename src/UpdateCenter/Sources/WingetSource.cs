using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class WingetSource(string wingetSource = "winget") : IPackageSource, ISearchableSource
{
    private static readonly string[] CommonFlags = ["--accept-source-agreements", "--disable-interactivity"];
    private static readonly string[] UpgradeFlags = ["--accept-package-agreements", .. CommonFlags];

    private const string UnknownVersion = "Unknown";

    // APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE: winget lists the newer version but none of its installers
    // can replace this install, such as a machine-wide installer for an app installed for one user.
    internal const int UpdateNotApplicable = unchecked((int)0x8A15002B);

    // The MSIX installer refuses without administrator rights, such as for a package provisioned for every user (WSL).
    internal const int MsixNeedsAdministrator = unchecked((int)0x80073D28);

    public string Name => wingetSource;

    public bool NeedsAdministrator(int exitCode) => exitCode == MsixNeedsAdministrator;

    public string? ExplainFailure(int exitCode) => exitCode == UpdateNotApplicable
        ? "Nothing changed: winget has a newer version, but no installer that fits how this app is installed here. If the app updates itself, pin it to stop seeing this update."
        : null;

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var list = ProcessRunner.RunAsync(new CommandSpec("winget", ["list", "--source", wingetSource, .. CommonFlags]), ct);
        var pins = wingetSource == "winget"
            ? ProcessRunner.RunAsync(new CommandSpec("winget", ["pin", "list", .. CommonFlags]), ct)
            : Task.FromResult(new ProcessResult(0, "", ""));
        var details = ProcessRunner.RunAsync(new CommandSpec("winget", ["list", "--source", wingetSource, "--details", .. CommonFlags]), ct);
        var listResult = await list;
        if (listResult.ExitCode != 0 && string.IsNullOrWhiteSpace(listResult.Output))
        {
            throw new InvalidOperationException($"winget list failed ({listResult.ExitCode}): {listResult.Error}");
        }

        var locations = ParseDetails((await details).Output)
            .Where(d => d.Value.ContainsKey("Installed Location"))
            .ToDictionary(d => d.Key, d => d.Value["Installed Location"], StringComparer.OrdinalIgnoreCase);
        return ParseList(listResult.Output, ParsePinnedIds((await pins).Output), wingetSource)
            .Select(p => p with { Location = locations.GetValueOrDefault(p.Id) })
            .ToList();
    }

    // winget will not upgrade a package whose installed version it cannot read unless told to.
    public CommandSpec UpdateCommand(PackageInfo package) =>
        new("winget", ["upgrade", "--id", package.Id, "--exact", "--source", wingetSource,
            .. package.VersionUnknown ? ["--include-unknown"] : Array.Empty<string>(), .. UpgradeFlags]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        [new("winget", ["upgrade", "--all", "--source", wingetSource, .. UpgradeFlags])];

    public CommandSpec InstallCommand(string id, string? version) =>
        new("winget", ["install", "--id", id, "--exact", "--source", wingetSource, .. version is null ? Array.Empty<string>() : ["--version", version], .. UpgradeFlags]);

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(new CommandSpec("winget", ["search", query, "--source", wingetSource, "--count", "40", .. CommonFlags]), ct);
        return ParseSearch(result.Output, wingetSource);
    }

    internal static IReadOnlyList<SearchHit> ParseSearch(string output, string source) =>
        TableParser.Parse(output)
            .Where(IsPackageRow)
            .Select(row => new SearchHit(source, row["Id"], row.GetValueOrDefault("Name") ?? row["Id"], row["Version"], null))
            .ToList();

    public CommandSpec UninstallCommand(PackageInfo package) =>
        new("winget", ["uninstall", "--id", package.Id, "--exact", "--source", wingetSource, .. CommonFlags]);

    public static CommandSpec PinCommand(string id, bool pin) =>
        new("winget", ["pin", pin ? "add" : "remove", "--id", id, "--exact", "--source", "winget", .. CommonFlags]);

    public async Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(new CommandSpec("winget", ["show", "--id", package.Id, "--exact", "--source", wingetSource, .. CommonFlags]), ct);
        return result.ExitCode == 0 ? ParseShow(result.Output) : SourceDetails.Empty;
    }

    internal static IReadOnlyList<PackageInfo> ParseList(string output, IReadOnlySet<string> pinnedIds, string source = "winget") =>
        TableParser.Parse(output)
            .Where(IsPackageRow)
            .Select(row =>
            {
                var available = row.GetValueOrDefault("Available");
                var offered = !string.IsNullOrEmpty(available);
                // The installer recorded no version, so winget cannot tell whether the offer is newer.
                var unknown = string.Equals(row["Version"], UnknownVersion, StringComparison.OrdinalIgnoreCase);
                return new PackageInfo(
                    source,
                    row["Id"],
                    row["Name"],
                    row["Version"],
                    offered ? available : unknown ? null : row["Version"],
                    offered && !unknown,
                    pinnedIds.Contains(row["Id"]),
                    VersionUnknown: unknown);
            })
            .ToList();

    internal static IReadOnlySet<string> ParsePinnedIds(string output) =>
        TableParser.Parse(output)
            .Where(IsPackageRow)
            .Select(row => row["Id"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyDictionary<string, Dictionary<string, string>> ParseDetails(string output)
    {
        var blocks = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;
        foreach (var line in Lines(output))
        {
            var header = DetailsHeader().Match(line);
            if (header.Success)
            {
                current = blocks[header.Groups["id"].Value] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (current is not null && KeyValue().Match(line) is { Success: true } pair)
            {
                current[pair.Groups["key"].Value] = pair.Groups["value"].Value.Trim();
            }
        }
        return blocks;
    }

    internal static SourceDetails ParseShow(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dependencies = new List<string>();
        string? openKey = null;
        int? dependencyIndent = null;

        foreach (var line in Lines(output))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }
            var indent = line.Length - line.TrimStart().Length;

            if (dependencyIndent is { } depth)
            {
                if (indent > depth)
                {
                    dependencies.Add(trimmed.Split(' ')[0]);
                    continue;
                }
                dependencyIndent = null;
            }

            if (trimmed.StartsWith("- Package Dependencies:", StringComparison.OrdinalIgnoreCase))
            {
                dependencyIndent = indent;
            }
            else if (indent == 0)
            {
                var pair = KeyValue().Match(line);
                openKey = pair.Success ? pair.Groups["key"].Value : null;
                if (openKey is not null)
                {
                    values[openKey] = pair.Groups["value"].Value.Trim();
                }
            }
            else if (openKey == "Description")
            {
                values[openKey] = (values[openKey] + "\n" + trimmed).Trim();
            }
        }

        return new SourceDetails(
            values.GetValueOrDefault("Description"),
            values.GetValueOrDefault("Publisher"),
            NullIfEmpty(values.GetValueOrDefault("Homepage")) ?? NullIfEmpty(values.GetValueOrDefault("Publisher Url")),
            NullIfEmpty(values.GetValueOrDefault("Release Notes Url")),
            NullIfEmpty(values.GetValueOrDefault("License")),
            dependencies);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static IEnumerable<string> Lines(string output) =>
        output.Split('\n').Select(TextCleaner.LastSegment);

    private static bool IsPackageRow(Dictionary<string, string> row) =>
        row.TryGetValue("Id", out var id) && id.Length > 0 && !id.Contains(' ')
        && row.TryGetValue("Version", out var version) && version.Length > 0;

    [GeneratedRegex(@"^\(\d+/\d+\)\s+(?<name>.+?)\s+\[(?<id>[^\]\s]+)\]\s*$")]
    private static partial Regex DetailsHeader();

    [GeneratedRegex(@"^\s*(?<key>[A-Za-z][A-Za-z ]*?):(?:\s(?<value>.*)|$)")]
    private static partial Regex KeyValue();
}
