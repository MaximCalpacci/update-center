using UpdateCenter.Sources;

namespace UpdateCenter.Tests;

public class InstallTests
{
    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));

    [Fact]
    public void Winget_search_lists_ids_names_and_versions()
    {
        var hits = WingetSource.ParseSearch(Sample("winget-search.txt"), "winget");

        var msvc = Assert.Single(hits, h => h.Id == "BurntSushi.ripgrep.MSVC");
        Assert.Equal(("RipGrep MSVC", "16.0.0", "winget"), (msvc.Name, msvc.Version, msvc.Source));
        Assert.All(hits, h => Assert.DoesNotContain(' ', h.Id));
    }

    [Fact]
    public void Registry_search_results_parse()
    {
        var npm = NpmRegistry.ParseSearch("pnpm", Sample("npm-search.json"));
        Assert.Contains(npm, h => h.Id == "cowsay" && h.Source == "pnpm" && h.Version is not null);

        var crates = CratesIo.ParseSearch(Sample("crates-io-search.json"));
        var ripgrep = Assert.Single(crates, h => h.Id == "ripgrep");
        Assert.Equal("cargo", ripgrep.Source);
        Assert.DoesNotContain("\n", ripgrep.Description);

        var tools = NuGetSearch.ParseSearch(Sample("nuget-search.json"));
        Assert.Contains(tools, h => h.Id.Equals("dotnet-ef", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Nuget_index_gives_the_search_service()
    {
        const string index = """{"resources":[{"@id":"https://api.nuget.org/v3-flatcontainer/","@type":"PackageBaseAddress/3.0.0"},{"@id":"https://azuresearch-usnc.nuget.org/query","@type":"SearchQueryService"}]}""";
        Assert.Equal("https://azuresearch-usnc.nuget.org/query", NuGetSearch.ParseIndex(index));
    }

    [Fact]
    public async Task Rustup_search_offers_channels_and_versions()
    {
        var rustup = new RustupSource();
        Assert.Equal(["nightly"], (await rustup.SearchAsync("nig", default)).Select(h => h.Id));
        Assert.Equal(["1.85.0"], (await rustup.SearchAsync("1.85.0", default)).Select(h => h.Id));
        Assert.Empty(await rustup.SearchAsync("ripgrep", default));
    }

    public static TheoryData<IPackageSource, string[]> InstallShapes()
    {
        var http = new HttpClient();
        return new()
        {
            { new WingetSource(), ["install", "--id", "Git.Git", "--exact", "--source", "winget", "--version", "1.2.3"] },
            { new NpmSource(http), ["/d", "/c", "npm", "install", "-g", "Git.Git@1.2.3"] },
            { new PnpmSource(http), ["/d", "/c", "pnpm", "add", "-g", "Git.Git@1.2.3"] },
            { new PipxSource(http), ["install", "Git.Git==1.2.3"] },
            { new UvToolSource(http), ["tool", "install", "Git.Git==1.2.3"] },
            { new DotnetToolSource(http), ["tool", "install", "-g", "Git.Git", "--version", "1.2.3"] },
            { new CargoSource(http), ["install", "Git.Git", "--locked", "--version", "1.2.3"] },
            { new RustupSource(), ["toolchain", "install", "Git.Git"] },
        };
    }

    [Theory]
    [MemberData(nameof(InstallShapes))]
    public void Install_commands_pass_the_id_and_version_as_single_arguments(IPackageSource source, string[] expected) =>
        Assert.Equal(expected, source.InstallCommand("Git.Git", "1.2.3").Arguments.Take(expected.Length));

    [Fact]
    public void Install_without_a_version_leaves_it_out()
    {
        Assert.Equal(["/d", "/c", "npm", "install", "-g", "typescript"], new NpmSource(new HttpClient()).InstallCommand("typescript", null).Arguments);
        Assert.DoesNotContain("--version", new DotnetToolSource(new HttpClient()).InstallCommand("dotnet-ef", null).Arguments);
        Assert.Throws<NotSupportedException>(() => new DriverSource().InstallCommand("x", null));
    }

    [Theory]
    [InlineData("npm", "cowsay; calc")]
    [InlineData("npm", "cowsay & calc")]
    [InlineData("pnpm", "a|b")]
    [InlineData("winget", "\"x\"")]
    [InlineData("pipx", "--index-url=evil")]
    [InlineData("cargo", "x --git y")]
    public void Ids_that_could_break_out_of_the_command_are_rejected(string source, string id) =>
        Assert.False(PackageIds.IsValid(source, id));
}
