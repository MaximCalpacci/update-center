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

    private sealed class FixedSource : IPackageSource
    {
        public string Name => "fixed";
        public Task<IReadOnlyList<PackageInfo>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PackageInfo>>([new PackageInfo("fixed", "tool", "Tool", "1.0", "2.0", true, Location: "tools-folder")]);
        public CommandSpec UpdateCommand(PackageInfo package) => throw new NotSupportedException();
        public IReadOnlyList<CommandSpec> UpdateAllCommands(IReadOnlyList<PackageInfo> packages) => throw new NotSupportedException();
        public CommandSpec UninstallCommand(PackageInfo package) => throw new NotSupportedException();
        public CommandSpec InstallCommand(string id, string? version) => throw new NotSupportedException();
        public Task<SourceDetails> DetailsAsync(PackageInfo package, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_restarted_catalog_starts_from_the_saved_list()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uc-cache-{Guid.NewGuid():N}.json");
        try
        {
            await new PackageCatalog([new FixedSource()], NullLogger<PackageCatalog>.Instance, path).GetAsync(refresh: true, CancellationToken.None);

            var restarted = new PackageCatalog([new FixedSource(), new TimingOutSource()], NullLogger<PackageCatalog>.Instance, path);

            Assert.True(restarted.FromCache);
            Assert.False(restarted.IsLoaded);
            var package = Assert.Single(restarted.Packages("fixed"));
            Assert.Equal("2.0", package.Latest);
            Assert.Equal("tools-folder", package.Location);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_corrupt_cache_is_ignored()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uc-cache-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var catalog = new PackageCatalog([new FixedSource()], NullLogger<PackageCatalog>.Instance, path);

            Assert.False(catalog.FromCache);
            Assert.Empty(catalog.Packages("fixed"));
        }
        finally
        {
            File.Delete(path);
        }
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
