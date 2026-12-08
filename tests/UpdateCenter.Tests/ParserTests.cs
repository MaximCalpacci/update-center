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
