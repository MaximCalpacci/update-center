using System.Text.Json;

namespace UpdateCenter.Sources;

public sealed class PnpmSource(HttpClient http) : IPackageSource, ISearchableSource
{
    public string Name => "pnpm";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var installed = ProcessRunner.RunAsync(Pnpm("ls", "-g", "--depth=0", "--json"), ct);
        var outdated = ProcessRunner.RunAsync(Pnpm("outdated", "-g", "--format", "json"), ct);
        var installedResult = await installed;
        if (installedResult.ExitCode != 0 || string.IsNullOrWhiteSpace(installedResult.Output))
        {
            throw new InvalidOperationException($"pnpm ls failed ({installedResult.ExitCode}): {installedResult.Error}");
        }

        return Parse(installedResult.Output, (await outdated).Output)
            .Select(p => p.Location is null ? p : p with { Commands = NpmSource.ReadManifestFile(p.Location)?.Commands ?? [] })
            .ToList();
    }

    public CommandSpec UpdateCommand(PackageInfo package) => Pnpm("add", "-g", $"{package.Id}@latest");

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    public CommandSpec UninstallCommand(PackageInfo package) => Pnpm("remove", "-g", package.Id);

    public CommandSpec InstallCommand(string id, string? version) => Pnpm("add", "-g", version is null ? id : $"{id}@{version}");

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) => NpmRegistry.SearchAsync(http, Name, query, ct);

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct)
    {
        var manifest = package.Location is null ? null : NpmSource.ReadManifestFile(package.Location);
        return Task.FromResult(manifest is null
            ? SourceDetails.Empty
            : new SourceDetails(manifest.Description, manifest.Author, manifest.Homepage, null, manifest.License, manifest.Dependencies));
    }

    internal static IReadOnlyList<PackageInfo> Parse(string lsJson, string outdatedJson)
    {
        var latest = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(outdatedJson) && outdatedJson.TrimStart().StartsWith('{'))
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
        var projects = ls.RootElement.ValueKind == JsonValueKind.Array ? ls.RootElement.EnumerateArray().ToList() : [ls.RootElement];
        return projects
            .Where(project => project.TryGetProperty("dependencies", out var d) && d.ValueKind == JsonValueKind.Object)
            .SelectMany(project => project.GetProperty("dependencies").EnumerateObject())
            .Select(dependency =>
            {
                var version = Text(dependency.Value, "version") ?? "";
                var newest = latest.GetValueOrDefault(dependency.Name, version);
                return new PackageInfo("pnpm", dependency.Name, dependency.Name, version, newest, !Versions.SameVersion(newest, version),
                    Location: Text(dependency.Value, "path"));
            })
            .ToList();
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static CommandSpec Pnpm(params string[] arguments) => new("cmd.exe", ["/d", "/c", "pnpm", .. arguments]);
}
