namespace UpdateCenter.Sources;

public interface IPackageSource
{
    string Name { get; }

    Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct);

    CommandSpec UpdateCommand(PackageInfo package);

    IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages);

    CommandSpec UninstallCommand(PackageInfo package);

    // Callers check the id with PackageIds.IsValid and the version with PackageIds.IsValidVersion first.
    CommandSpec InstallCommand(string id, string? version);

    Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct);

    // A sentence for the user when a failed command's exit code has a known cause, otherwise null.
    string? ExplainFailure(int exitCode) => null;

    // True when a failed command's exit code means it needs administrator rights, so the job runs it again elevated.
    bool NeedsAdministrator(int exitCode) => false;
}

public sealed record SearchHit(string Source, string Id, string Name, string? Version, string? Description);

public interface ISearchableSource
{
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct);
}
