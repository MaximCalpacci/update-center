using System.Text.Json;

namespace UpdateCenter.Sources;

public sealed class NpmSource : IPackageSource
{
    public string Name => "npm";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var installed = ProcessRunner.RunAsync(Npm("ls", "-g", "--depth=0", "--json"), ct);
        var outdated = ProcessRunner.RunAsync(Npm("outdated", "-g", "--json"), ct);
        var installedResult = await installed;
        if (string.IsNullOrWhiteSpace(installedResult.Output))
        {
            throw new InvalidOperationException($"npm ls failed ({installedResult.ExitCode}): {installedResult.Error}");
        }
        return Parse(installedResult.Output, (await outdated).Output);
    }

    public CommandSpec UpdateCommand(PackageInfo package) => Npm("install", "-g", $"{package.Id}@latest");

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    internal static IReadOnlyList<PackageInfo> Parse(string lsJson, string outdatedJson)
    {
        var latest = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(outdatedJson))
        {
            using var outdated = JsonDocument.Parse(outdatedJson);
            foreach (var entry in outdated.RootElement.EnumerateObject())
            {
                if (entry.Value.TryGetProperty("latest", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    latest[entry.Name] = value.GetString()!;
                }
            }
        }

        using var ls = JsonDocument.Parse(lsJson);
        if (!ls.RootElement.TryGetProperty("dependencies", out var dependencies))
        {
            return [];
        }

        return dependencies.EnumerateObject()
            .Select(dependency =>
            {
                var version = dependency.Value.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
                var newest = latest.GetValueOrDefault(dependency.Name, version);
                return new PackageInfo("npm", dependency.Name, dependency.Name, version, newest, newest != version);
            })
            .ToList();
    }

    private static CommandSpec Npm(params string[] arguments) => new("cmd.exe", ["/d", "/c", "npm", .. arguments]);
}
