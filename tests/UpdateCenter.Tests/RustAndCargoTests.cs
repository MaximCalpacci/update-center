using UpdateCenter.Sources;

namespace UpdateCenter.Tests;

public class RustAndCargoTests
{
    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));

    [Fact]
    public void Rustup_lists_toolchains_with_the_default_and_path()
    {
        var toolchain = Assert.Single(RustupSource.ParseToolchains(Sample("rustup-toolchain-list.txt")));

        Assert.Equal("stable-x86_64-pc-windows-msvc", toolchain.Name);
        Assert.True(toolchain.IsDefault);
        Assert.EndsWith(@".rustup\toolchains\stable-x86_64-pc-windows-msvc", toolchain.Path);
    }

    [Fact]
    public void Rustup_check_reads_current_and_available_versions_and_skips_rustup_itself()
    {
        var current = RustupSource.ParseCheck(Sample("rustup-check.txt"));
        var stable = Assert.Single(current);
        Assert.Equal(("1.100.1", (string?)null), (stable.Value.Current, stable.Value.Available));

        var updates = RustupSource.ParseCheck(Sample("rustup-check-update.txt"));
        Assert.Equal(2, updates.Count);
        Assert.Equal(("1.99.0", "1.100.1"), (updates["stable-x86_64-pc-windows-msvc"].Current, updates["stable-x86_64-pc-windows-msvc"].Available));
        Assert.Null(updates["nightly-x86_64-pc-windows-msvc"].Available);
        Assert.False(updates.ContainsKey("rustup"));
    }

    [Fact]
    public void Rustup_packages_combine_list_and_check()
    {
        var toolchains = new List<RustupSource.Toolchain> { new("stable-x86_64-pc-windows-msvc", true, null), new("beta-x86_64-pc-windows-msvc", false, null) };
        var packages = RustupSource.Combine(toolchains, RustupSource.ParseCheck(Sample("rustup-check-update.txt")));

        var stable = packages.Single(p => p.Id.StartsWith("stable"));
        Assert.Equal(("1.99.0", "1.100.1", true), (stable.Installed, stable.Latest, stable.UpdateAvailable));
        Assert.Contains("cargo", stable.Commands!);
        var beta = packages.Single(p => p.Id.StartsWith("beta"));
        Assert.Equal(("?", (string?)null, false), (beta.Installed, beta.Latest, beta.UpdateAvailable));
    }

    [Fact]
    public void Cargo_install_list_reads_crates_origins_and_binaries()
    {
        // Written from cargo's documented format: nothing is installed with cargo install on this machine.
        var crates = CargoSource.ParseList(Sample("cargo-install-list.txt"));

        Assert.Equal(["cargo-update", "mytool", "ripgrep", "tokei"], crates.Select(c => c.Name));
        var update = crates[0];
        Assert.Equal(("13.4.0", true), (update.Version, update.FromRegistry));
        Assert.Equal(["cargo-install-update", "cargo-install-update-config"], update.Binaries);
        Assert.Equal(["rg"], crates[2].Binaries);
        Assert.False(crates[1].FromRegistry);
        Assert.Equal(@"C:\src\mytool", crates[1].Origin);
        Assert.False(crates[3].FromRegistry);
        Assert.Empty(CargoSource.ParseList(""));
    }

    [Fact]
    public void Crates_io_gives_the_latest_stable_version_and_details()
    {
        var info = CratesIo.Parse(Sample("crates-io-crate.json"));

        Assert.Equal("16.0.0", info.Latest);
        Assert.Equal("https://github.com/BurntSushi/ripgrep", info.Details.Homepage);
        Assert.Equal("Unlicense OR MIT", info.Details.License);
        Assert.StartsWith("ripgrep is a line-oriented search tool", info.Details.Description);
        Assert.DoesNotContain("\n", info.Details.Description);
    }

    [Fact]
    public void Cargo_and_rustup_commands_have_the_expected_shape()
    {
        var cargo = new CargoSource(new HttpClient());
        var crate = new PackageInfo("cargo", "ripgrep", "ripgrep", "14.1.1", "16.0.0", true);
        Assert.Equal(["install", "ripgrep", "--locked"], cargo.UpdateCommand(crate).Arguments);
        Assert.Equal(["uninstall", "ripgrep"], cargo.UninstallCommand(crate).Arguments);
        Assert.Equal(["install", "ripgrep", "--locked", "--version", "14.0.0"], cargo.InstallCommand("ripgrep", "14.0.0").Arguments);

        var rustup = new RustupSource();
        var toolchain = new PackageInfo("rustup", "stable-x86_64-pc-windows-msvc", "stable", "1.99.0", "1.100.1", true);
        Assert.Equal(["update", "stable-x86_64-pc-windows-msvc"], rustup.UpdateCommand(toolchain).Arguments);
        Assert.Equal(["toolchain", "uninstall", "stable-x86_64-pc-windows-msvc"], rustup.UninstallCommand(toolchain).Arguments);
    }
}
