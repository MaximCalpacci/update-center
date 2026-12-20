using UpdateCenter.Sources;

namespace UpdateCenter.Tests;

public class ParserTests
{
    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));

    [Fact]
    public void Winget_list_reads_every_package_with_installed_and_available_versions()
    {
        var packages = WingetSource.ParseList(Sample("winget-list.txt"), new HashSet<string>());

        Assert.Equal(100, packages.Count);
        var sevenZip = Assert.Single(packages, p => p.Id == "7zip.7zip");
        Assert.Equal("7-Zip 24.08 (x64)", sevenZip.Name);
        Assert.Equal("24.08", sevenZip.Installed);
        Assert.Equal("26.06", sevenZip.Latest);
        Assert.True(sevenZip.UpdateAvailable);

        var zoom = Assert.Single(packages, p => p.Id == "Zoom.Zoom.EXE");
        Assert.Equal("7.1.9 (48550)", zoom.Installed);
        Assert.Equal("7.2.5 (51704)", zoom.Latest);

        var ytDlp = Assert.Single(packages, p => p.Id == "yt-dlp.yt-dlp");
        Assert.False(ytDlp.UpdateAvailable);
        Assert.Equal(ytDlp.Installed, ytDlp.Latest);
    }

    [Fact]
    public void Winget_list_does_not_count_an_offer_for_an_unknown_installed_version_as_an_update()
    {
        var packages = WingetSource.ParseList(Sample("winget-list-unknown.txt"), new HashSet<string>());

        var mega = Assert.Single(packages, p => p.Id == "Mega.MEGASync");
        Assert.True(mega.VersionUnknown);
        Assert.False(mega.UpdateAvailable);
        Assert.Equal("6.7.1.0", mega.Latest);

        // winget itself offers these: the installed version is known to be older than the bound.
        var launcher = Assert.Single(packages, p => p.Id == "Python.Launcher");
        Assert.False(launcher.VersionUnknown);
        Assert.True(launcher.UpdateAvailable);
        Assert.Equal("< 3.14.7", launcher.Installed);
        Assert.True(Assert.Single(packages, p => p.Id == "Ubisoft.Connect").UpdateAvailable);

        var sevenZip = Assert.Single(packages, p => p.Id == "7zip.7zip");
        Assert.False(sevenZip.VersionUnknown);
        Assert.False(sevenZip.UpdateAvailable);
    }

    [Fact]
    public void Winget_update_of_an_unknown_version_passes_include_unknown()
    {
        var source = new WingetSource();
        var unknown = new PackageInfo("winget", "Mega.MEGASync", "MEGAsync", "Unknown", "6.7.1.0", false, VersionUnknown: true);

        Assert.Contains("--include-unknown", source.UpdateCommand(unknown).Arguments);
        Assert.DoesNotContain("--include-unknown", source.UpdateCommand(unknown with { VersionUnknown = false }).Arguments);
    }

    [Fact]
    public void Winget_explains_an_update_that_does_not_fit_the_installed_app()
    {
        // Exit code winget returned for Epic Games Launcher, installed per user while winget offers a machine-wide MSI.
        IPackageSource source = new WingetSource();

        Assert.Contains("pin it", source.ExplainFailure(-1978335189));
        Assert.Null(source.ExplainFailure(1));
        Assert.Null(((IPackageSource)new NpmSource(new HttpClient())).ExplainFailure(-1978335189));
    }

    [Fact]
    public void Winget_runs_again_as_administrator_when_the_msix_installer_needs_it()
    {
        // Exit code winget returned upgrading Windows Subsystem for Linux (Microsoft.WSL) without administrator rights.
        IPackageSource source = new WingetSource();

        Assert.True(source.NeedsAdministrator(-2147009240));
        Assert.False(source.NeedsAdministrator(-1978335189));
        Assert.False(((IPackageSource)new NpmSource(new HttpClient())).NeedsAdministrator(-2147009240));
    }

    [Fact]
    public void Winget_upgrade_table_skips_the_summary_line()
    {
        var packages = WingetSource.ParseList(Sample("winget-upgrade.txt"), new HashSet<string>());

        Assert.Equal(28, packages.Count);
        Assert.All(packages, p => Assert.True(p.UpdateAvailable));
    }

    [Fact]
    public void Winget_pin_list_marks_pinned_packages()
    {
        Assert.Empty(WingetSource.ParsePinnedIds(Sample("winget-pin-list.txt")));

        var pinned = WingetSource.ParsePinnedIds(Sample("winget-pin-list-pinned.txt"));
        Assert.Equal(["Helm.Helm", "Kubernetes.kubectl"], pinned.Order());
    }

    [Fact]
    public void Table_parser_keeps_only_text_after_the_last_carriage_return()
    {
        var output = "  \\ \r  | \rName  Id\r\n-------------\r\nFoo   foo.bar\r\n";

        var row = Assert.Single(TableParser.Parse(output));
        Assert.Equal("Foo", row["Name"]);
        Assert.Equal("foo.bar", row["Id"]);
    }

    [Fact]
    public void Uv_marks_outdated_tools_with_latest_version()
    {
        var packages = UvToolSource.Parse(Sample("uv-list.txt"), Sample("uv-outdated.txt"));

        var tool = Assert.Single(packages);
        Assert.Equal("graphifyy", tool.Id);
        Assert.Equal("0.8.35", tool.Installed);
        Assert.Equal("0.9.128", tool.Latest);
        Assert.True(tool.UpdateAvailable);
    }

    [Fact]
    public void Npm_combines_installed_and_outdated()
    {
        var packages = NpmSource.Parse(Sample("npm-ls.json"), Sample("npm-outdated.json"));

        Assert.Equal(5, packages.Count);
        var npm = Assert.Single(packages, p => p.Id == "npm");
        Assert.Equal("11.18.0", npm.Installed);
        Assert.Equal("11.21.3", npm.Latest);
        Assert.True(npm.UpdateAvailable);
        Assert.False(Assert.Single(packages, p => p.Id == "graphql-cli").UpdateAvailable);
    }

    [Fact]
    public void Dotnet_and_pipx_installed_lists_parse()
    {
        var tool = Assert.Single(DotnetToolSource.ParseInstalled("""{"version":1,"data":[{"packageId":"dotnet-ef","version":"9.0.6","commands":["dotnet-ef"]}]}"""));
        Assert.Equal(("dotnet-ef", "9.0.6"), (tool.Id, tool.Version));
        Assert.Equal(["dotnet-ef"], tool.Commands);

        var pipx = Assert.Single(PipxSource.ParseInstalled("""{"venvs":{"claude-swap":{"metadata":{"main_package":{"package":"claude-swap","package_version":"1.2.0"}}}}}"""));
        Assert.Equal(("claude-swap", "1.2.0"), (pipx.Name, pipx.Version));
        Assert.Null(pipx.Location);
    }

    [Fact]
    public void Pipx_location_is_the_venv_folder_above_the_scripts()
    {
        var venv = PipxSource.ParseInstalled(Sample("pipx-list.json")).First(v => v.Name == "claude-swap");

        Assert.EndsWith(@"pipx\venvs\claude-swap", venv.Location);
        Assert.Contains("claude-swap", venv.Commands);
    }

    [Fact]
    public void Winget_details_map_ids_to_installed_locations()
    {
        var details = WingetSource.ParseDetails(Sample("winget-list-details.txt"));

        Assert.Equal(@"C:\Program Files\7-Zip\", details["7zip.7zip"]["Installed Location"]);
        Assert.Equal("Igor Pavlov", details["7zip.7zip"]["Publisher"]);
        Assert.False(details["AdGuard.AdGuard"].ContainsKey("Installed Location"));
        Assert.StartsWith(@"C:\Program Files\WindowsApps\Claude_", details["Anthropic.Claude"]["Installed Location"]);
    }

    [Fact]
    public void Winget_show_reads_links_license_and_package_dependencies()
    {
        var git = WingetSource.ParseShow(Sample("winget-show.txt"));
        Assert.Equal("https://gitforwindows.org/", git.Homepage);
        Assert.Equal("GPL-2.0", git.License);
        Assert.Equal("https://github.com/git-for-windows/git/releases/tag/v2.56.1.windows.2", git.ReleaseNotesUrl);
        Assert.StartsWith("Git is a free and open source", git.Description);
        Assert.Contains("Git for Windows focuses", git.Description);
        Assert.Empty(git.Dependencies!);

        var terminal = WingetSource.ParseShow(Sample("winget-show-deps.txt"));
        Assert.Equal(["Microsoft.UI.Xaml.2.8"], terminal.Dependencies);
    }

    [Fact]
    public void Uv_show_paths_gives_location_and_executables()
    {
        var tool = Assert.Single(UvToolSource.Parse(Sample("uv-list-paths.txt"), Sample("uv-outdated.txt")));

        Assert.EndsWith(@"uv\tools\graphifyy", tool.Location);
        Assert.Equal(["graphify", "graphify-mcp"], tool.Commands);
        Assert.Equal("0.9.128", tool.Installed);
    }

    [Fact]
    public void Npm_manifest_gives_bin_commands_dependencies_and_repository_link()
    {
        var manifest = NpmSource.ParseManifest(Sample("npm-package.json"));

        Assert.Equal(["graphql"], manifest.Commands);
        Assert.Contains("@graphql-cli/common", manifest.Dependencies);
        Assert.Equal("https://github.com/Urigo/graphql-cli", manifest.Homepage);
        Assert.Equal("MIT", manifest.License);

        var single = NpmSource.ParseManifest("""{"name":"@scope/tool","bin":"cli.js","repository":"git+https://github.com/a/b.github.io.git"}""");
        Assert.Equal(["tool"], single.Commands);
        Assert.Equal("https://github.com/a/b.github.io", single.Homepage);
    }

    [Fact]
    public void Msstore_list_uses_the_msstore_source_name()
    {
        var packages = WingetSource.ParseList(Sample("msstore-list.txt"), new HashSet<string>(), "msstore");

        Assert.Equal(2, packages.Count);
        Assert.All(packages, p => Assert.Equal("msstore", p.Source));
        var todo = Assert.Single(packages, p => p.Id == "9NBLGGH5R558");
        Assert.Equal("2.150.1.0", todo.Latest);
        Assert.True(todo.UpdateAvailable);
        Assert.False(Assert.Single(packages, p => p.Id == "9NKSQGP7F2NH").UpdateAvailable);
    }

    [Fact]
    public void Pnpm_combines_global_list_and_outdated()
    {
        var packages = PnpmSource.Parse(Sample("pnpm-ls.json"), Sample("pnpm-outdated.json"));

        Assert.Equal(2, packages.Count);
        var typescript = Assert.Single(packages, p => p.Id == "typescript");
        Assert.Equal(("5.6.3", "5.9.2", true), (typescript.Installed, typescript.Latest, typescript.UpdateAvailable));
        Assert.EndsWith(@"node_modules\typescript", typescript.Location);
        var biome = Assert.Single(packages, p => p.Id == "@biomejs/biome");
        Assert.False(biome.UpdateAvailable);

        Assert.Empty(PnpmSource.Parse("""[{"path":"C:\\pnpm\\global\\v11","private":true,"dependencies":{}}]""", "{}"));
    }

    [Fact]
    public void PowerShell_modules_parse_single_object_and_gallery_versions()
    {
        var module = Assert.Single(PowerShellModuleSource.ParseInstalled(Sample("psmodule-installed.json")));
        Assert.Equal(("ImportExcel", "7.8.10", "PSGallery"), (module.Name, module.Version, module.Repository));
        Assert.Equal("https://github.com/dfinke/ImportExcel", module.ProjectUri);
        Assert.DoesNotContain("\r", module.Description);

        Assert.Single(PowerShellModuleSource.ParseInstalled("""{"Name":"Pester","Version":"5.7.1"}"""));
        Assert.Empty(PowerShellModuleSource.ParseInstalled("[]"));

        var latest = PowerShellModuleSource.ParseLatest(Sample("psmodule-find.json"));
        Assert.Equal("2.2.6", latest["powershellget"]);
        Assert.Empty(PowerShellModuleSource.ParseLatest(""));
    }

    [Fact]
    public void Tool_modules_cannot_be_deleted()
    {
        Assert.NotNull(PackageInsights.ProtectedReason("psmodule", new PackageInfo("psmodule", "PowerShellGet", "PowerShellGet", "2.2.5", "2.2.5", false)));
        Assert.Null(PackageInsights.ProtectedReason("psmodule", new PackageInfo("psmodule", "ImportExcel", "ImportExcel", "7.8.10", "7.8.10", false)));
    }

    [Fact]
    public void PowerShell_module_names_with_quotes_never_reach_a_command()
    {
        Assert.Equal("'Az.Accounts'", PowerShellModuleSource.Quote("Az.Accounts"));
        Assert.Throws<ArgumentException>(() => PowerShellModuleSource.Quote("a’; Write-Output INJECTED; ’"));
        Assert.Throws<ArgumentException>(() => PowerShellModuleSource.Quote("a'; rm x; '"));
        Assert.Empty(PowerShellModuleSource.ParseInstalled("""[{"Name":"a’; calc; ’","Version":"1.0"}]"""));
    }

    [Fact]
    public void Msstore_commands_target_the_msstore_source()
    {
        var source = new WingetSource("msstore");
        var app = new PackageInfo("msstore", "9NBLGGH5R558", "Microsoft To Do", "1", "2", true);

        Assert.Equal("msstore", source.Name);
        Assert.Contains("msstore", source.UpdateCommand(app).Arguments);
        Assert.Contains("msstore", source.UninstallCommand(app).Arguments);
        Assert.Contains("msstore", Assert.Single(source.UpdateAllCommands([app])).Arguments);
    }

    [Fact]
    public void Nuspec_and_pypi_metadata_parse()
    {
        var ef = DotnetToolSource.ParseNuspec(Sample("dotnet-ef.nuspec"));
        Assert.Equal("https://docs.microsoft.com/ef/core/", ef.Homepage);
        Assert.Equal("MIT", ef.License);

        using var pypi = System.Text.Json.JsonDocument.Parse(Sample("pypi-graphifyy.json"));
        var graphify = PyPi.ParseDetails(pypi.RootElement.GetProperty("info"));
        Assert.Equal("https://graphify.com", graphify.Homepage);
        Assert.Equal("Apache-2.0", graphify.License);
        Assert.Contains("networkx", graphify.Dependencies!);
        Assert.Contains("tree-sitter", graphify.Dependencies!);
        Assert.Contains("tomli", graphify.Dependencies!);
    }
}
