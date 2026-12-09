using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class PowerShellModuleSource : IPackageSource
{
    private const string Prelude = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " +
        "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072; ";

    private readonly ConcurrentDictionary<string, Installed> _installed = new(StringComparer.OrdinalIgnoreCase);

    public string Name => "psmodule";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(PowerShell(
            "$m = @(Get-InstalledModule -ErrorAction SilentlyContinue | Select-Object Name, @{n='Version';e={[string]$_.Version}}, " +
            "InstalledLocation, Repository, Description, Author, @{n='ProjectUri';e={[string]$_.ProjectUri}}); " +
            "ConvertTo-Json -InputObject $m -Depth 3 -Compress"), ct);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
        {
            throw new InvalidOperationException($"Get-InstalledModule failed ({result.ExitCode}): {result.Error}");
        }

        var installed = ParseInstalled(result.Output);
        _installed.Clear();
        foreach (var module in installed)
        {
            _installed[module.Name] = module;
        }

        var galleryNames = installed.Where(m => string.Equals(m.Repository, "PSGallery", StringComparison.OrdinalIgnoreCase)).Select(m => m.Name).ToList();
        var latest = galleryNames.Count == 0
            ? new Dictionary<string, string>()
            : ParseLatest((await ProcessRunner.RunAsync(PowerShell(
                $"$r = @(Find-Module -Name @({string.Join(',', galleryNames.Select(Quote))}) -Repository PSGallery -ErrorAction SilentlyContinue | " +
                "Select-Object Name, @{n='Version';e={[string]$_.Version}}); ConvertTo-Json -InputObject $r -Compress"), ct)).Output);

        return installed
            .Select(m =>
            {
                // Null when the gallery lookup failed or skipped the module, so the page shows "unknown" rather than "current".
                var newest = latest.GetValueOrDefault(m.Name);
                return new PackageInfo("psmodule", m.Name, m.Name, m.Version, newest,
                    newest is not null && !Versions.SameVersion(newest, m.Version), Location: m.Location);
            })
            .ToList();
    }

    public CommandSpec UpdateCommand(PackageInfo package) =>
        PowerShell($"Update-Module -Name {Quote(package.Id)} -Force -ErrorAction Stop; Get-InstalledModule -Name {Quote(package.Id)} | Format-Table Name, Version -AutoSize");

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) =>
        packages.Where(p => p.UpdateAvailable).Select(UpdateCommand).ToList();

    public CommandSpec InstallCommand(string id, string? version) =>
        PowerShell($"Install-Module -Name {Quote(id)} -Repository PSGallery -Scope CurrentUser -Force -AllowClobber -ErrorAction Stop{(version is null ? "" : $" -RequiredVersion '{version}'")}");

    public CommandSpec UninstallCommand(PackageInfo package) =>
        PowerShell($"Uninstall-Module -Name {Quote(package.Id)} -AllVersions -Force -ErrorAction Stop");

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) =>
        Task.FromResult(_installed.TryGetValue(package.Id, out var module)
            ? new SourceDetails(module.Description, module.Author, module.ProjectUri, null, null, [])
            : SourceDetails.Empty);

    internal sealed record Installed(string Name, string Version, string? Location, string? Repository, string? Description, string? Author, string? ProjectUri);

    internal static IReadOnlyList<Installed> ParseInstalled(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Items(document.RootElement)
            .Select(m => new Installed(
                Text(m, "Name") ?? "",
                Text(m, "Version") ?? "",
                Text(m, "InstalledLocation"),
                Text(m, "Repository"),
                Text(m, "Description")?.Replace("\r\n", "\n"),
                Text(m, "Author"),
                Text(m, "ProjectUri")))
            .Where(m => IsSafeName(m.Name))
            .ToList();
    }

    internal static Dictionary<string, string> ParseLatest(string json)
    {
        var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
        {
            return latest;
        }
        using var document = JsonDocument.Parse(json);
        foreach (var module in Items(document.RootElement))
        {
            if (Text(module, "Name") is { } name && Text(module, "Version") is { } version)
            {
                latest[name] = version;
            }
        }
        return latest;
    }

    private static IEnumerable<JsonElement> Items(JsonElement root) =>
        root.ValueKind switch
        {
            JsonValueKind.Array => root.EnumerateArray().ToList(),
            JsonValueKind.Object => [root],
            _ => [],
        };

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    // PowerShell also treats typographic quotes as string delimiters, so only plain module names may reach a -Command string.
    internal static string Quote(string value) =>
        IsSafeName(value) ? $"'{value}'" : throw new ArgumentException($"Unexpected PowerShell module name: {value}", nameof(value));

    internal static bool IsSafeName(string value) => SafeName().IsMatch(value);

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")]
    private static partial Regex SafeName();

    private static CommandSpec PowerShell(string script) =>
        new("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", Prelude + script]);
}
