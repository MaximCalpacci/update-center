using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class CargoSource(HttpClient http) : IPackageSource, ISearchableSource
{
    public string Name => "cargo";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(new CommandSpec("cargo", ["install", "--list"]), ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"cargo install --list failed ({result.ExitCode}): {result.Error}");
        }

        var packages = new List<PackageInfo>();
        foreach (var crate in ParseList(result.Output))
        {
            var info = crate.FromRegistry ? await CratesIo.GetAsync(http, crate.Name, ct) : null;
            var latest = info?.Latest;
            packages.Add(new PackageInfo("cargo", crate.Name, crate.Name, crate.Version, latest,
                latest is not null && !Versions.SameVersion(latest, crate.Version), Commands: crate.Binaries));
        }
        return packages;
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("cargo", ["install", package.Id, "--locked"]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    public CommandSpec UninstallCommand(PackageInfo package) => new("cargo", ["uninstall", package.Id]);

    public CommandSpec InstallCommand(string id, string? version) =>
        new("cargo", ["install", id, "--locked", .. version is null ? Array.Empty<string>() : ["--version", version]]);

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct) => CratesIo.SearchAsync(http, query, ct);

    public async Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) =>
        (await CratesIo.GetAsync(http, package.Id, ct))?.Details ?? SourceDetails.Empty;

    internal sealed record InstalledCrate(string Name, string Version, string? Origin, IReadOnlyList<string> Binaries)
    {
        public bool FromRegistry => Origin is null;
    }

    // "name vX.Y.Z:" or "name vX.Y.Z (path or git url):", then one indented line per binary.
    internal static IReadOnlyList<InstalledCrate> ParseList(string output)
    {
        var crates = new List<InstalledCrate>();
        string? name = null, version = null, origin = null;
        var binaries = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }
            if (char.IsWhiteSpace(line[0]))
            {
                binaries.Add(Path.GetFileNameWithoutExtension(line.Trim()));
                continue;
            }
            Flush();
            var header = Header().Match(line);
            if (header.Success)
            {
                (name, version) = (header.Groups["name"].Value, header.Groups["version"].Value);
                origin = header.Groups["origin"].Success ? header.Groups["origin"].Value : null;
            }
        }
        Flush();
        return crates;

        void Flush()
        {
            if (name is not null && version is not null)
            {
                crates.Add(new InstalledCrate(name, version, origin, binaries.ToList()));
            }
            (name, version, origin) = (null, null, null);
            binaries.Clear();
        }
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9_-]+) v(?<version>[^\s:]+)(?: \((?<origin>[^)]*)\))?:\s*$")]
    private static partial Regex Header();
}

public sealed record CrateInfo(string? Latest, SourceDetails Details);

// crates.io asks API clients for at most one request per second.
public static class CratesIo
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, CrateInfo Info)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);
    private static DateTimeOffset _last = DateTimeOffset.MinValue;

    public static async Task<CrateInfo?> GetAsync(HttpClient http, string name, CancellationToken ct)
    {
        if (Cache.TryGetValue(name, out var cached) && DateTimeOffset.Now - cached.At < CacheFor)
        {
            return cached.Info;
        }
        await Gate.WaitAsync(ct);
        try
        {
            var wait = _last + TimeSpan.FromSeconds(1) - DateTimeOffset.Now;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
            _last = DateTimeOffset.Now;
            using var response = await http.GetAsync($"https://crates.io/api/v1/crates/{Uri.EscapeDataString(name)}", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            var info = Parse(await response.Content.ReadAsStringAsync(ct));
            Cache[name] = (DateTimeOffset.Now, info);
            return info;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<IReadOnlyList<SearchHit>> SearchAsync(HttpClient http, string query, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var wait = _last + TimeSpan.FromSeconds(1) - DateTimeOffset.Now;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
            _last = DateTimeOffset.Now;
            using var response = await http.GetAsync($"https://crates.io/api/v1/crates?q={Uri.EscapeDataString(query)}&per_page=20", ct);
            response.EnsureSuccessStatusCode();
            return ParseSearch(await response.Content.ReadAsStringAsync(ct));
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static IReadOnlyList<SearchHit> ParseSearch(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("crates").EnumerateArray()
            .Select(c => new SearchHit("cargo", Text(c, "name") ?? "", Text(c, "name") ?? "",
                Text(c, "max_stable_version") ?? Text(c, "max_version"), Text(c, "description")?.Replace('\n', ' ').Trim()))
            .Where(h => h.Id.Length > 0)
            .ToList();
    }

    internal static CrateInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var crate = document.RootElement.GetProperty("crate");
        var latest = Text(crate, "max_stable_version") ?? Text(crate, "max_version");
        string? license = null;
        if (document.RootElement.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Array)
        {
            license = versions.EnumerateArray().Where(v => Text(v, "num") == latest).Select(v => Text(v, "license")).FirstOrDefault()
                ?? versions.EnumerateArray().Select(v => Text(v, "license")).FirstOrDefault(l => l is not null);
        }
        return new CrateInfo(latest, new SourceDetails(
            Text(crate, "description")?.Replace('\n', ' ').Trim(),
            null,
            Text(crate, "homepage") ?? Text(crate, "repository"),
            null,
            license));
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
}
