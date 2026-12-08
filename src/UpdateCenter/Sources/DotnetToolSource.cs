using System.Text.Json;
using NuGet.Versioning;

namespace UpdateCenter.Sources;

public sealed class DotnetToolSource(HttpClient http) : IPackageSource
{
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
            return new PackageInfo("dotnet", tool.Id, tool.Id, tool.Version, latest ?? tool.Version, hasUpdate);
        }));
        return packages;
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("dotnet", ["tool", "update", "-g", package.Id]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    internal static IReadOnlyList<(string Id, string Version)> ParseInstalled(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("data").EnumerateArray()
            .Select(tool => (tool.GetProperty("packageId").GetString() ?? "", tool.GetProperty("version").GetString() ?? ""))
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
