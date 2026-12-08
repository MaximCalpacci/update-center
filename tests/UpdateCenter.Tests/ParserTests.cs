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
        var tools = DotnetToolSource.ParseInstalled("""{"version":1,"data":[{"packageId":"dotnet-ef","version":"9.0.6","commands":["dotnet-ef"]}]}""");
        Assert.Equal(("dotnet-ef", "9.0.6"), Assert.Single(tools));

        var pipx = PipxSource.ParseInstalled("""{"venvs":{"claude-swap":{"metadata":{"main_package":{"package":"claude-swap","package_version":"1.2.0"}}}}}""");
        Assert.Equal(("claude-swap", "1.2.0"), Assert.Single(pipx));
    }
}
