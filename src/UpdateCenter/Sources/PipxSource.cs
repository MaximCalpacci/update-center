using System.Text.Json;

namespace UpdateCenter.Sources;

public sealed class PipxSource(HttpClient http) : IPackageSource
{
    public string Name => "pipx";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(new CommandSpec("pipx", ["list", "--json"]), ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"pipx list failed ({result.ExitCode}): {result.Error}");
        }

        var installed = ParseInstalled(result.Output);
        var packages = await Task.WhenAll(installed.Select(async p =>
        {
            var latest = await PyPi.LatestVersionAsync(http, p.Name, ct);
            return new PackageInfo("pipx", p.Name, p.Name, p.Version, latest ?? p.Version, latest is not null && !Versions.SameVersion(latest, p.Version));
        }));
        return packages;
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("pipx", ["upgrade", package.Id]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        [new("pipx", ["upgrade-all"])];

    internal static IReadOnlyList<(string Name, string Version)> ParseInstalled(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("venvs").EnumerateObject()
            .Select(venv =>
            {
                var main = venv.Value.GetProperty("metadata").GetProperty("main_package");
                return (main.GetProperty("package").GetString() ?? venv.Name, main.GetProperty("package_version").GetString() ?? "");
            })
            .ToList();
    }
}

public static class PyPi
{
    public static async Task<string?> LatestVersionAsync(HttpClient http, string package, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"https://pypi.org/pypi/{Uri.EscapeDataString(package)}/json", ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return document.RootElement.GetProperty("info").GetProperty("version").GetString();
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}
