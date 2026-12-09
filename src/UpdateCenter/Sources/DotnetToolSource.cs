using System.Text.Json;
using System.Xml.Linq;
using NuGet.Versioning;

namespace UpdateCenter.Sources;

public sealed class DotnetToolSource(HttpClient http) : IPackageSource, ISearchableSource
{
    private static readonly string StoreRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", ".store");

    public string Name => "dotnet";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(new CommandSpec("dotnet", ["tool", "list", "-g", "--format", "json"]), ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet tool list failed ({result.ExitCode}): {result.Error}");
        }

        var packages = await Task.WhenAll(ParseInstalled(result.Output).Select(async tool =>
        {
            var latest = await LatestStableAsync(tool.Id, ct);
            var hasUpdate = latest is not null
                && NuGetVersion.TryParse(tool.Version, out var current)
                && NuGetVersion.Parse(latest) > current;
            var location = Path.Combine(StoreRoot, tool.Id.ToLowerInvariant());
            return new PackageInfo("dotnet", tool.Id, tool.Id, tool.Version, latest ?? tool.Version, hasUpdate,
                Location: Directory.Exists(location) ? location : null, Commands: tool.Commands);
        }));
        return packages;
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("dotnet", ["tool", "update", "-g", package.Id]);

    public CommandSpec InstallCommand(string id, string? version) =>
        new("dotnet", ["tool", "install", "-g", id, .. version is null ? Array.Empty<string>() : ["--version", version]]);

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) => NuGetSearch.SearchToolsAsync(http, query, ct);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    public CommandSpec UninstallCommand(PackageInfo package) => new("dotnet", ["tool", "uninstall", "-g", package.Id]);

    public async Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct)
    {
        var id = package.Id.ToLowerInvariant();
        var version = package.Installed.ToLowerInvariant();
        try
        {
            using var response = await http.GetAsync($"https://api.nuget.org/v3-flatcontainer/{id}/{version}/{id}.nuspec", ct);
            return response.IsSuccessStatusCode ? ParseNuspec(await response.Content.ReadAsStringAsync(ct)) : SourceDetails.Empty;
        }
        catch (HttpRequestException)
        {
            return SourceDetails.Empty;
        }
    }

    internal static SourceDetails ParseNuspec(string xml)
    {
        var metadata = XDocument.Parse(xml).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
        string? Value(string name) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value is { Length: > 0 } v ? v : null;

        var dependencies = metadata?.Descendants().Where(e => e.Name.LocalName == "dependency")
            .Select(e => (string?)e.Attribute("id"))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        return new SourceDetails(Value("description"), Value("authors"), Value("projectUrl"), Value("releaseNotes") is { } notes && notes.StartsWith("http") ? notes : null,
            Value("license") ?? Value("licenseUrl"), dependencies);
    }

    internal static IReadOnlyList<(string Id, string Version, IReadOnlyList<string> Commands)> ParseInstalled(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("data").EnumerateArray()
            .Select(tool => (
                tool.GetProperty("packageId").GetString() ?? "",
                tool.GetProperty("version").GetString() ?? "",
                (IReadOnlyList<string>)(tool.TryGetProperty("commands", out var commands)
                    ? commands.EnumerateArray().Select(c => c.GetString() ?? "").Where(c => c.Length > 0).ToList()
                    : [])))
            .ToList();
    }

    private async Task<string?> LatestStableAsync(string id, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"https://api.nuget.org/v3-flatcontainer/{id.ToLowerInvariant()}/index.json", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return document.RootElement.GetProperty("versions").EnumerateArray()
                .Select(v => NuGetVersion.TryParse(v.GetString(), out var parsed) ? parsed : null)
                .Where(v => v is { IsPrerelease: false })
                .Max()?.ToNormalizedString();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}
