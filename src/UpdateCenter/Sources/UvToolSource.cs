using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class UvToolSource : IPackageSource
{
    public string Name => "uv";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var all = ProcessRunner.RunAsync(new CommandSpec("uv", ["tool", "list"]), ct);
        var outdated = ProcessRunner.RunAsync(new CommandSpec("uv", ["tool", "list", "--outdated"]), ct);
        var allResult = await all;
        if (allResult.ExitCode != 0)
        {
            throw new InvalidOperationException($"uv tool list failed ({allResult.ExitCode}): {allResult.Error}");
        }
        return Parse(allResult.Output, (await outdated).Output);
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("uv", ["tool", "upgrade", package.Id]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        [new("uv", ["tool", "upgrade", "--all"])];

    internal static IReadOnlyList<PackageInfo> Parse(string listOutput, string outdatedOutput)
    {
        var latest = ToolLines(outdatedOutput)
            .Where(m => m.Groups["latest"].Success)
            .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["latest"].Value);

        return ToolLines(listOutput)
            .Select(m =>
            {
                var name = m.Groups["name"].Value;
                var version = m.Groups["version"].Value;
                var newest = latest.GetValueOrDefault(name, version);
                return new PackageInfo("uv", name, name, version, newest, newest != version);
            })
            .ToList();
    }

    private static IEnumerable<Match> ToolLines(string output) =>
        output.Replace("\r\n", "\n").Split('\n')
            .Select(line => ToolLine().Match(line))
            .Where(m => m.Success);

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*) v(?<version>\S+)(?: \[latest: (?<latest>[^\]]+)\])?")]
    private static partial Regex ToolLine();
}
