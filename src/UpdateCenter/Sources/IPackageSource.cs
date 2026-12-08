namespace UpdateCenter.Sources;

public interface IPackageSource
{
    string Name { get; }

    Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct);

    CommandSpec UpdateCommand(PackageInfo package);

    IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages);

    CommandSpec UninstallCommand(PackageInfo package);

    Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct);
}
