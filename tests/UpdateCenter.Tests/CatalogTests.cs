using Microsoft.Extensions.Logging.Abstractions;
using UpdateCenter.Sources;

namespace UpdateCenter.Tests;

public class CatalogTests
{
    private sealed class TimingOutSource : IPackageSource
    {
        public string Name => "slow";
        public Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct) => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout");
        public CommandSpec UpdateCommand(PackageInfo package) => throw new NotSupportedException();
        public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) => throw new NotSupportedException();
        public CommandSpec UninstallCommand(PackageInfo package) => throw new NotSupportedException();

        public CommandSpec InstallCommand(string id, string? version) => throw new NotSupportedException();
        public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_registry_timeout_becomes_the_source_error_instead_of_escaping()
    {
        var catalog = new PackageCatalog([new TimingOutSource()], NullLogger<PackageCatalog>.Instance);

        var results = await catalog.GetAsync(refresh: true, CancellationToken.None);

        var result = Assert.Single(results);
        Assert.Contains("Timeout", result.Error);
        Assert.Empty(result.Packages);
    }

    [Fact]
    public async Task A_real_shutdown_still_cancels_the_refresh()
    {
        var catalog = new PackageCatalog([new TimingOutSource()], NullLogger<PackageCatalog>.Instance);
        using var stopping = new CancellationTokenSource();
        await stopping.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.GetAsync(refresh: true, stopping.Token));
    }
}
