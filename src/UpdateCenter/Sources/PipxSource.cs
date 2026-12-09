using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed class PipxSource(HttpClient http) : IPackageSource, ISearchableSource
{
    public string Name => "pipx";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(new CommandSpec("pipx", ["list", "--json"]), ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"pipx list failed ({result.ExitCode}): {result.Error}");
        }

        var packages = await Task.WhenAll(ParseInstalled(result.Output).Select(async p =>
        {
            var latest = await PyPi.LatestVersionAsync(http, p.Name, ct);
            return new PackageInfo("pipx", p.Name, p.Name, p.Version, latest ?? p.Version,
                latest is not null && !Versions.SameVersion(latest, p.Version), Location: p.Location, Commands: p.Commands);
        }));
        return packages;
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("pipx", ["upgrade", package.Id]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        [new("pipx", ["upgrade-all"])];

    public CommandSpec UninstallCommand(PackageInfo package) => new("pipx", ["uninstall", package.Id]);

    public CommandSpec InstallCommand(string id, string? version) => new("pipx", ["install", version is null ? id : $"{id}=={version}"]);

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) => PyPi.SearchExactAsync(http, Name, query, ct);

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) => PyPi.DetailsAsync(http, package.Id, ct);

    internal sealed record Installed(string Name, string Version, string? Location, IReadOnlyList<string> Commands);

    internal static IReadOnlyList<Installed> ParseInstalled(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("venvs").EnumerateObject()
            .Select(venv =>
            {
                var main = venv.Value.GetProperty("metadata").GetProperty("main_package");
                var appPaths = main.TryGetProperty("app_paths", out var paths)
                    ? paths.EnumerateArray().Select(p => p.GetProperty("__Path__").GetString()).OfType<string>().ToList()
                    : [];
                var location = appPaths.Count > 0 ? Path.GetDirectoryName(Path.GetDirectoryName(appPaths[0])) : null;
                var commands = main.TryGetProperty("apps", out var apps)
                    ? apps.EnumerateArray().Select(a => Path.GetFileNameWithoutExtension(a.GetString() ?? "")).Where(a => a.Length > 0).ToList()
                    : [];
                return new Installed(
                    main.GetProperty("package").GetString() ?? venv.Name,
                    main.GetProperty("package_version").GetString() ?? "",
                    location,
                    commands);
            })
            .ToList();
    }
}

public static partial class PyPi
{
    public static async Task<string?> LatestVersionAsync(HttpClient http, string package, CancellationToken ct)
    {
        using var document = await FetchAsync(http, package, ct);
        return document?.RootElement.GetProperty("info").GetProperty("version").GetString();
    }

    // PyPI has no search API, so only an exact project name is found.
    public static async Task<IReadOnlyList<SearchHit>> SearchExactAsync(HttpClient http, string source, string query, CancellationToken ct)
    {
        using var document = await FetchAsync(http, query.Trim(), ct);
        if (document is null)
        {
            return [];
        }
        var info = document.RootElement.GetProperty("info");
        var name = Text(info, "name") ?? query;
        return [new SearchHit(source, name, name, Text(info, "version"), Text(info, "summary"))];
    }

    public static async Task<SourceDetails> DetailsAsync(HttpClient http, string package, CancellationToken ct)
    {
        using var document = await FetchAsync(http, package, ct);
        return document is null ? SourceDetails.Empty : ParseDetails(document.RootElement.GetProperty("info"));
    }

    internal static SourceDetails ParseDetails(JsonElement info)
    {
        var urls = info.TryGetProperty("project_urls", out var projectUrls) && projectUrls.ValueKind == JsonValueKind.Object
            ? projectUrls.EnumerateObject().Where(u => u.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(u => u.Name.ToLowerInvariant(), u => u.Value.GetString()!)
            : [];
        var homepage = Text(info, "home_page") ?? urls.GetValueOrDefault("homepage") ?? urls.GetValueOrDefault("source") ?? urls.GetValueOrDefault("repository");
        var releaseNotes = urls.FirstOrDefault(u => u.Key.Contains("changelog") || u.Key.Contains("release") || u.Key.Contains("changes")).Value;

        var license = Text(info, "license_expression") ?? Text(info, "license");
        if (license is { Length: > 60 })
        {
            license = license.Split('\n')[0];
        }

        var dependencies = info.TryGetProperty("requires_dist", out var requires) && requires.ValueKind == JsonValueKind.Array
            ? requires.EnumerateArray()
                .Select(r => r.GetString() ?? "")
                .Where(r => !r.Contains("extra ==") && !r.Contains("extra=="))
                .Select(r => RequirementName().Match(r).Value)
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

        return new SourceDetails(Text(info, "summary"), Text(info, "author") ?? Text(info, "author_email"), homepage, releaseNotes, license, dependencies);
    }

    private static async Task<JsonDocument?> FetchAsync(HttpClient http, string package, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"https://pypi.org/pypi/{Uri.EscapeDataString(package)}/json", ct);
            return response.IsSuccessStatusCode ? JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*")]
    private static partial Regex RequirementName();
}
