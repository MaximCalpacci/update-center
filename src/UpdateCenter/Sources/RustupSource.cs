using System.Text.RegularExpressions;

namespace UpdateCenter.Sources;

public sealed partial class RustupSource : IPackageSource, ISearchableSource
{
    private static volatile string? _defaultToolchain;

    public string Name => "rustup";

    public async Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct)
    {
        var list = ProcessRunner.RunAsync(new CommandSpec("rustup", ["toolchain", "list", "-v"]), ct);
        var check = ProcessRunner.RunAsync(new CommandSpec("rustup", ["check"]), ct);
        var listResult = await list;
        if (listResult.ExitCode != 0)
        {
            throw new InvalidOperationException($"rustup toolchain list failed ({listResult.ExitCode}): {listResult.Error}");
        }
        var toolchains = ParseToolchains(listResult.Output);
        _defaultToolchain = toolchains.FirstOrDefault(t => t.IsDefault)?.Name;
        return Combine(toolchains, ParseCheck((await check).Output));
    }

    public CommandSpec UpdateCommand(PackageInfo package) => new("rustup", ["update", package.Id]);

    public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) => [new("rustup", ["update"])];

    public CommandSpec UninstallCommand(PackageInfo package) => new("rustup", ["toolchain", "uninstall", package.Id]);

    public CommandSpec InstallCommand(string id, string? version) => new("rustup", ["toolchain", "install", id]);

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var q = query.Trim().ToLowerInvariant();
        IReadOnlyList<SearchHit> hits = Channel().IsMatch(q)
            ? [new SearchHit(Name, q, $"Rust {q}", null, "Install this toolchain with rustup.")]
            : new[] { "stable", "beta", "nightly" }.Where(c => c.StartsWith(q, StringComparison.Ordinal))
                .Select(c => new SearchHit(Name, c, $"Rust {c}", null, "Install this toolchain with rustup.")).ToList();
        return Task.FromResult(hits);
    }

    public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) =>
        Task.FromResult(new SourceDetails(
            $"Rust toolchain {package.Id}{(package.Id == _defaultToolchain ? ", the default" : "")}. rustup installs rustc, cargo and the standard library for it.",
            "The Rust Project",
            "https://rust-lang.org",
            "https://blog.rust-lang.org/releases/",
            "MIT OR Apache-2.0"));

    public static string? ProtectedReason(PackageInfo package) =>
        package.Id == _defaultToolchain ? "It is the default Rust toolchain; make another one the default with rustup default first." : null;

    internal sealed record Toolchain(string Name, bool IsDefault, string? Path);

    internal sealed record CheckLine(string Current, string? Available);

    internal static IReadOnlyList<Toolchain> ParseToolchains(string output) =>
        output.Split('\n')
            .Select(line => ToolchainLine().Match(line.Trim()))
            .Where(m => m.Success)
            .Select(m => new Toolchain(
                m.Groups["name"].Value,
                m.Groups["flags"].Value.Contains("default", StringComparison.OrdinalIgnoreCase),
                m.Groups["path"].Success && m.Groups["path"].Value.Length > 0 ? m.Groups["path"].Value.Trim() : null))
            .ToList();

    // "rustup - ..." is rustup updating itself, which the winget package Rustlang.Rustup already covers.
    internal static IReadOnlyDictionary<string, CheckLine> ParseCheck(string output) =>
        output.Split('\n')
            .Select(line => CheckEntry().Match(line.Trim()))
            .Where(m => m.Success && m.Groups["name"].Value != "rustup")
            .ToDictionary(
                m => m.Groups["name"].Value,
                m => new CheckLine(m.Groups["current"].Value, m.Groups["available"].Success ? m.Groups["available"].Value : null),
                StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<PackageInfo> Combine(IReadOnlyList<Toolchain> toolchains, IReadOnlyDictionary<string, CheckLine> check) =>
        toolchains.Select(t =>
        {
            var status = check.GetValueOrDefault(t.Name);
            var installed = status?.Current ?? "?";
            return new PackageInfo("rustup", t.Name, t.Name, installed, status?.Available ?? status?.Current, status?.Available is not null,
                Location: t.Path, Commands: ["rustc", "cargo", "rustdoc", "rustfmt", "cargo-clippy", "clippy-driver", "cargo-fmt"]);
        }).ToList();

    [GeneratedRegex(@"^(stable|beta|nightly|\d+\.\d+(\.\d+)?)(-[a-z0-9_-]+)?$")]
    private static partial Regex Channel();

    [GeneratedRegex(@"^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)(?:\s+\((?<flags>[^)]*)\))?(?:\s+(?<path>\S.*))?$")]
    private static partial Regex ToolchainLine();

    [GeneratedRegex(@"^(?<name>\S+)\s+-\s+(?:up to date|update available)\s*:\s*(?<current>\S+)(?:.*?->\s*(?<available>\S+))?", RegexOptions.IgnoreCase)]
    private static partial Regex CheckEntry();
}
