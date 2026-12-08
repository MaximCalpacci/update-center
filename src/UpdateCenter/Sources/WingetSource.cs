namespace UpdateCenter.Sources;

public sealed class WingetSource : IPackageSource
{
    private static readonly string[] CommonFlags = ["--accept-source-agreements", "--disable-interactivity"];
    private static readonly string[] UpgradeFlags = ["--accept-package-agreements", .. CommonFlags];

    public string Name => "winget";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var list = ProcessRunner.RunAsync(new CommandSpec("winget", ["list", "--source", "winget", .. CommonFlags]), ct);
        var pins = ProcessRunner.RunAsync(new CommandSpec("winget", ["pin", "list", .. CommonFlags]), ct);
        var listResult = await list;
        if (listResult.ExitCode != 0 && string.IsNullOrWhiteSpace(listResult.Output))
        {
            throw new InvalidOperationException($"winget list failed ({listResult.ExitCode}): {listResult.Error}");
        }
        return ParseList(listResult.Output, ParsePinnedIds((await pins).Output));
    }

    public CommandSpec UpdateCommand(PackageInfo package) =>
        new("winget", ["upgrade", "--id", package.Id, "--exact", "--source", "winget", .. UpgradeFlags]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        [new("winget", ["upgrade", "--all", "--source", "winget", .. UpgradeFlags])];

    internal static IReadOnlyList<PackageInfo> ParseList(string output, IReadOnlySet<string> pinnedIds) =>
        TableParser.Parse(output)
            .Where(IsPackageRow)
            .Select(row =>
            {
                var available = row.GetValueOrDefault("Available");
                var hasUpdate = !string.IsNullOrEmpty(available);
                return new PackageInfo(
                    "winget",
                    row["Id"],
                    row["Name"],
                    row["Version"],
                    hasUpdate ? available : row["Version"],
                    hasUpdate,
                    pinnedIds.Contains(row["Id"]));
            })
            .ToList();

    internal static IReadOnlySet<string> ParsePinnedIds(string output) =>
        TableParser.Parse(output)
            .Where(IsPackageRow)
            .Select(row => row["Id"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsPackageRow(Dictionary<string, string> row) =>
        row.TryGetValue("Id", out var id) && id.Length > 0 && !id.Contains(' ')
        && row.TryGetValue("Version", out var version) && version.Length > 0;
}
