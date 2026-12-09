using System.Text.Json;

namespace UpdateCenter.Sources;

public sealed class NpmSource(HttpClient http) : IPackageSource, ISearchableSource
{
    public string Name => "npm";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var installed = ProcessRunner.RunAsync(Npm("ls", "-g", "--depth=0", "--json"), ct);
        var outdated = ProcessRunner.RunAsync(Npm("outdated", "-g", "--json"), ct);
        var root = ProcessRunner.RunAsync(Npm("root", "-g"), ct);
        var installedResult = await installed;
        if (string.IsNullOrWhiteSpace(installedResult.Output))
        {
            throw new InvalidOperationException($"npm ls failed ({installedResult.ExitCode}): {installedResult.Error}");
        }

        var rootPath = (await root).Output.Trim();
        return Parse(installedResult.Output, (await outdated).Output)
            .Select(p =>
            {
                if (rootPath.Length == 0)
                {
                    return p;
                }
                var location = Path.Combine(rootPath, p.Id.Replace('/', Path.DirectorySeparatorChar));
                var manifest = ReadManifestFile(location);
                return p with { Location = location, Commands = manifest?.Commands ?? [] };
            })
            .ToList();
    }

    public CommandSpec UpdateCommand(PackageInfo package) => Npm("install", "-g", $"{package.Id}@latest");

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    public CommandSpec UninstallCommand(PackageInfo package) => Npm("uninstall", "-g", package.Id);

    public CommandSpec InstallCommand(string id, string? version) => Npm("install", "-g", version is null ? id : $"{id}@{version}");

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) => NpmRegistry.SearchAsync(http, Name, query, ct);

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct)
    {
        var manifest = package.Location is null ? null : ReadManifestFile(package.Location);
        return Task.FromResult(manifest is null
            ? SourceDetails.Empty
            : new SourceDetails(manifest.Description, manifest.Author, manifest.Homepage, null, manifest.License, manifest.Dependencies));
    }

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

    internal sealed record Manifest(
        IReadOnlyList<string> Commands,
        IReadOnlyList<string> Dependencies,
        string? Homepage,
        string? License,
        string? Description,
        string? Author);

    internal static Manifest ParseManifest(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var name = Text(root, "name") ?? "";

        IReadOnlyList<string> commands = root.TryGetProperty("bin", out var bin) ? bin.ValueKind switch
        {
            JsonValueKind.String => [name.Split('/')[^1]],
            JsonValueKind.Object => bin.EnumerateObject().Select(b => b.Name).ToList(),
            _ => [],
        } : [];

        var dependencies = new[] { "dependencies", "peerDependencies" }
            .Where(key => root.TryGetProperty(key, out var section) && section.ValueKind == JsonValueKind.Object)
            .SelectMany(key => root.GetProperty(key).EnumerateObject().Select(d => d.Name))
            .Distinct()
            .ToList();

        var homepage = Text(root, "homepage");
        if (homepage is null && root.TryGetProperty("repository", out var repository))
        {
            homepage = repository.ValueKind == JsonValueKind.String ? repository.GetString() : Text(repository, "url");
            homepage = homepage?.Replace("git+https://", "https://").Replace("git://", "https://");
            if (homepage?.EndsWith(".git", StringComparison.OrdinalIgnoreCase) == true)
            {
                homepage = homepage[..^4];
            }
        }

        var author = root.TryGetProperty("author", out var a)
            ? a.ValueKind == JsonValueKind.String ? a.GetString() : Text(a, "name")
            : null;

        return new Manifest(commands, dependencies, homepage, Text(root, "license"), Text(root, "description"), author);
    }

    internal static Manifest? ReadManifestFile(string location)
    {
        try
        {
            return ParseManifest(File.ReadAllText(Path.Combine(location, "package.json")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static CommandSpec Npm(params string[] arguments) => new("cmd.exe", ["/d", "/c", "npm", .. arguments]);
}
