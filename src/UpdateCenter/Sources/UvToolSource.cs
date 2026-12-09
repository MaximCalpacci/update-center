using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class UvToolSource(HttpClient http) : IPackageSource, ISearchableSource
{
    public string Name => "uv";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var all = ProcessRunner.RunAsync(new CommandSpec("uv", ["tool", "list", "--show-paths"]), ct);
        var outdated = ProcessRunner.RunAsync(new CommandSpec("uv", ["tool", "list", "--outdated"]), ct);
        var allResult = await all;
        if (allResult.ExitCode != 0)
        {
            throw new InvalidOperationException($"uv tool list failed ({allResult.ExitCode}): {allResult.Error}");
        }
        return Parse(allResult.Output, (await outdated).Output);
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("uv", ["tool", "upgrade", package.Id]);

    public CommandSpec InstallCommand(string id, string? version) => new("uv", ["tool", "install", version is null ? id : $"{id}=={version}"]);

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) => PyPi.SearchExactAsync(http, Name, query, ct);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        [new("uv", ["tool", "upgrade", "--all"])];

    public CommandSpec UninstallCommand(PackageInfo package) => new("uv", ["tool", "uninstall", package.Id]);

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) => PyPi.DetailsAsync(http, package.Id, ct);

    internal static IReadOnlyList<PackageInfo> Parse(string listOutput, string outdatedOutput)
    {
        var latest = Lines(outdatedOutput)
            .Select(line => ToolLine().Match(line))
            .Where(m => m.Success && m.Groups["latest"].Success)
            .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["latest"].Value);

        var packages = new List<PackageInfo>();
        foreach (var line in Lines(listOutput))
        {
            if (ToolLine().Match(line) is { Success: true } tool)
            {
                var name = tool.Groups["name"].Value;
                var version = tool.Groups["version"].Value;
                var newest = latest.GetValueOrDefault(name, version);
                var location = tool.Groups["path"].Success ? tool.Groups["path"].Value : null;
                packages.Add(new PackageInfo("uv", name, name, version, newest, newest != version, Location: location, Commands: []));
            }
            else if (packages.Count > 0 && ExecutableLine().Match(line) is { Success: true } exe)
            {
                var last = packages[^1];
                packages[^1] = last with { Commands = [.. last.Commands!, Path.GetFileNameWithoutExtension(exe.Groups["exe"].Value)] };
            }
        }
        return packages;
    }

    private static IEnumerable<string> Lines(string output) => output.Replace("\r\n", "\n").Split('\n');

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*) v(?<version>\S+)(?: \[latest: (?<latest>[^\]]+)\])?(?: \((?<path>.+)\))?\s*$")]
    private static partial Regex ToolLine();

    [GeneratedRegex(@"^- (?<exe>\S+)")]
    private static partial Regex ExecutableLine();
}
