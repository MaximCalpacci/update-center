namespace UpdateCenter.Sources;

public interface IPackageSource
{
    string Name { get; }

    Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct);

    CommandSpec UpdateCommand(PackageInfo package);

    IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages);
}
