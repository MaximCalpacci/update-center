using System.Text;
using System.Text.Json;

namespace UpdateCenter.Tests;

public class PathAndToolsTests
{
    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));

    private static IReadOnlyList<PathEntry> SampleEntries() =>
        JsonSerializer.Deserialize<List<PathEntry>>(Sample("path-entries.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static int[] Indexes(IEnumerable<PathIssue> issues, string kind, string scope) =>
        issues.Where(i => i.Kind == kind && i.Scope == scope).Select(i => i.Index).Order().ToArray();

    [Fact]
    public void Real_path_issues_are_found()
    {
        var issues = PathHealth.Analyze(SampleEntries());

        Assert.Equal([10, 11, 15], Indexes(issues, "missing", "User"));
        Assert.Equal([7], Indexes(issues, "missing", "Machine"));
        Assert.Equal([12, 13, 16, 20], Indexes(issues, "duplicate", "User"));
        Assert.Equal([29], Indexes(issues, "empty", "User"));
        Assert.Empty(Indexes(issues, "duplicate", "Machine"));
    }

    [Fact]
    public void Variables_trailing_slashes_and_case_count_as_the_same_folder()
    {
        var entries = new List<PathEntry>
        {
            new("Machine", 0, @"C:\Tools", @"C:\Tools", true),
            new("User", 0, @"%USERPROFILE%\bin", @"C:\Users\me\bin", true),
            new("User", 1, @"C:\Users\me\BIN\", @"C:\Users\me\BIN\", true),
            new("User", 2, @"c:\tools", @"c:\tools", true),
            new("User", 3, "\"C:\\Quoted\"", @"C:\Quoted", true),
        };

        var issues = PathHealth.Analyze(entries);

        Assert.Equal([1], Indexes(issues, "duplicate", "User"));
        Assert.Equal([2], Indexes(issues, "duplicate-across", "User"));
        Assert.Equal([3], Indexes(issues, "empty", "User"));
    }

    [Fact]
    public void Shadowed_commands_name_the_folder_that_wins()
    {
        var entries = new List<PathEntry>
        {
            new("Machine", 0, @"C:\Python", @"C:\Python", true),
            new("User", 0, @"C:\Apps", @"C:\Apps", true),
        };
        var files = new Dictionary<string, string[]> { [@"C:\Python"] = ["python", "pip"], [@"C:\Apps"] = ["python", "rtk"] };

        var shadowed = Assert.Single(PathHealth.Analyze(entries, folder => files[folder]), i => i.Kind == "shadowed");

        Assert.Equal(("User", 0), (shadowed.Scope, shadowed.Index));
        Assert.Contains(@"python (uses C:\Python)", shadowed.Message);
        Assert.DoesNotContain("rtk", shadowed.Message);
    }

    [Fact]
    public void Removing_entries_keeps_the_rest_and_their_variables()
    {
        var value = new PathValue("User", @"C:\a;%USERPROFILE%\.dotnet\tools;C:\missing;;C:\b", true);

        Assert.Equal(@"C:\a;%USERPROFILE%\.dotnet\tools;C:\b", PathHealth.Remove(value, [2, 3]));
        Assert.Null(PathHealth.Remove(value, [9]));
        Assert.Null(PathHealth.Remove(value, []));
        Assert.Null(PathHealth.Remove(value, [-1]));
    }

    [Fact]
    public void Backups_are_written_listed_and_read_back_by_name_only()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"uc-path-{Guid.NewGuid():N}");
        try
        {
            var writer = new PathWriter(folder);
            var at = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero).ToLocalTime();
            var first = writer.Backup(new PathValue("User", @"C:\a;C:\b", true), at);
            var second = writer.Backup(new PathValue("User", @"C:\a", true), at);

            Assert.Matches(@"^user-\d{8}-\d{6}\.txt$", first);
            Assert.NotEqual(first, second);
            Assert.Equal(@"C:\a;C:\b", writer.ReadBackup(first));
            Assert.Null(writer.ReadBackup(@"..\settings.json"));
            Assert.Null(writer.ReadBackup("user-20261209-103000.txt.bak"));
            var listed = writer.List();
            Assert.Equal(2, listed.Count);
            Assert.All(listed, b => Assert.Equal("User", b.Scope));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Path_write_script_keeps_the_value_kind_and_needs_admin_only_for_machine()
    {
        var user = PathWriter.WriteCommand("User", @"%USERPROFILE%\bin;C:\O'Neil", true, "clean user PATH");
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(user.Arguments[^1]));

        Assert.False(user.Elevated);
        Assert.Contains(@"-Path 'HKCU:\Environment'", script);
        Assert.Contains(@"-Value '%USERPROFILE%\bin;C:\O''Neil' -PropertyType ExpandString", script);
        Assert.Contains("SendMessageTimeout", script);

        var machine = PathWriter.WriteCommand("Machine", @"C:\a", false, "clean machine PATH");
        Assert.True(machine.Elevated);
        Assert.Contains("-PropertyType String", Encoding.Unicode.GetString(Convert.FromBase64String(machine.Arguments[^1])));
    }

    [Fact]
    public void Tools_are_managed_installed_by_an_installer_or_unmanaged()
    {
        ToolFile File(string folder, string name) => new(name, Path.Combine(folder, name), folder);
        var files = new List<ToolFile>
        {
            File(@"C:\Users\me\AppData\Roaming\npm", "tsc.cmd"),
            File(@"C:\Users\me\.dotnet\tools", "dotnet-ef.exe"),
            File(@"C:\Program Files\7-Zip", "7z.exe"),
            File(@"C:\Users\me\AppData\Local\Programs\mongosh", "mongosh.exe"),
            File(@"C:\Users\me\.local\bin", "rtk.exe"),
            File(@"C:\Users\me\.local\bin", "claude.exe"),
            File(@"C:\Windows\System32", "where.exe"),
        };
        var packages = new List<PackageInfo>
        {
            new("npm", "typescript", "typescript", "5.6.3", "5.6.3", false, Commands: ["tsc", "tsserver"]),
            new("dotnet", "dotnet-ef", "dotnet-ef", "9.0.6", "9.0.6", false, Commands: ["dotnet-ef"]),
            new("winget", "7zip.7zip", "7-Zip", "24.08", "26.06", true, Location: @"C:\Program Files\7-Zip\"),
        };
        var apps = new List<InstalledApp> { new("MongoDB Shell", @"C:\Users\me\AppData\Local\Programs\mongosh\") };

        var tools = ToolScanner.Classify(files, packages, apps, ["CLAUDE.EXE"], [@"C:\Windows"]);

        Assert.Equal(ToolKinds.Managed, tools.Single(t => t.Name == "tsc.cmd").Kind);
        Assert.Equal(ToolKinds.Managed, tools.Single(t => t.Name == "dotnet-ef.exe").Kind);
        Assert.Equal(ToolKinds.Managed, tools.Single(t => t.Name == "7z.exe").Kind);
        var mongosh = tools.Single(t => t.Name == "mongosh.exe");
        Assert.Equal((ToolKinds.Installer, "MongoDB Shell"), (mongosh.Kind, mongosh.InstalledBy));
        Assert.Equal(ToolKinds.Unmanaged, tools.Single(t => t.Name == "rtk.exe").Kind);
        Assert.DoesNotContain(tools, t => t.Name == "claude.exe");
        Assert.DoesNotContain(tools, t => t.Name == "where.exe");
    }

    [Fact]
    public void Program_files_pip_and_cargo_folders_name_their_installer()
    {
        ToolFile File(string folder, string name) => new(name, Path.Combine(folder, name), folder);
        var files = new List<ToolFile>
        {
            File(@"C:\Program Files\Microsoft SQL Server\170\Tools\Binn", "SqlLocalDB.exe"),
            File(@"C:\Program Files\GitHub CLI", "gh.exe"),
            File(@"C:\Users\me\AppData\Local\Programs\Python\Python313\Scripts", "fonttools.exe"),
            File(@"C:\Users\me\AppData\Roaming\Python\Python313\Scripts", "pipx.exe"),
            File(@"C:\Users\me\.cargo\bin", "cargo.exe"),
            File(@"C:\Users\me\mongodb-database-tools", "mongodump.exe"),
        };

        var tools = ToolScanner.Classify(files, [], [], [], [], [@"C:\Program Files", @"C:\Program Files (x86)"]);

        Assert.Equal("Microsoft SQL Server", tools.Single(t => t.Name == "SqlLocalDB.exe").InstalledBy);
        Assert.Equal("GitHub CLI", tools.Single(t => t.Name == "gh.exe").InstalledBy);
        Assert.Equal("pip", tools.Single(t => t.Name == "fonttools.exe").InstalledBy);
        Assert.Equal("pip", tools.Single(t => t.Name == "pipx.exe").InstalledBy);
        Assert.Equal("rustup and cargo", tools.Single(t => t.Name == "cargo.exe").InstalledBy);
        Assert.Equal(ToolKinds.Unmanaged, tools.Single(t => t.Name == "mongodump.exe").Kind);
    }

    [Fact]
    public void Recycling_needs_another_copy_of_the_command_outside_windows_apps()
    {
        var old = @"C:\Users\me\.local\bin\rtk.exe";
        ToolFile File(string folder, string name) => new(name, Path.Combine(folder, name), folder);

        Assert.True(ToolScanner.HasOtherCopy(old, [File(@"C:\Users\me\.local\bin", "rtk.exe"), File(@"C:\Users\me\AppData\Local\Microsoft\WinGet\Links", "rtk.exe")]));
        Assert.False(ToolScanner.HasOtherCopy(old, [File(@"C:\Users\me\.local\bin", "rtk.exe")]));
        Assert.False(ToolScanner.HasOtherCopy(@"C:\Python313\python.exe", [File(@"C:\Users\me\AppData\Local\Microsoft\WindowsApps", "python.exe")]));
        Assert.True(ToolScanner.HasOtherCopy(old, [File(@"C:\Tools", "rtk.cmd")]));
    }

    [Fact]
    public void App_folders_come_from_the_icon_and_uninstaller_when_install_location_is_empty()
    {
        var folders = ToolScanner.AppFolders("", @"C:\Users\me\AppData\Local\Kiri\app-0.5.1\kiri.exe,0",
            @"""C:\Users\me\AppData\Local\Kiri\Update.exe"" --uninstall").ToList();

        Assert.Contains(@"C:\Users\me\AppData\Local\Kiri\app-0.5.1", folders);
        Assert.Contains(@"C:\Users\me\AppData\Local\Kiri", folders);
        Assert.Empty(ToolScanner.AppFolders(null, null, "MsiExec.exe /X{1234}"));
        Assert.Equal(@"C:\Tools\app.exe", ToolScanner.ExePath(@"C:\Tools\app.exe /uninstall"));
    }

    [Fact]
    public void Winget_search_needs_an_exact_command_or_name()
    {
        var kubectl = ToolScanner.ParseSearch(Sample("winget-search-command.txt"), "kubectl", byCommand: true);
        Assert.Equal(("Kubernetes.kubectl", "1.37.4"), (kubectl!.Id, kubectl.Version));
        Assert.Null(ToolScanner.ParseSearch(Sample("winget-search-command.txt"), "kube", byCommand: true));

        var rtk = ToolScanner.ParseSearch(Sample("winget-search-name.txt"), "rtk", byCommand: false);
        Assert.Equal("rtk-ai.rtk", rtk!.Id);
        Assert.Null(ToolScanner.ParseSearch(Sample("winget-search-name.txt"), "kill", byCommand: false));
        Assert.Null(ToolScanner.ParseSearch("No package found matching input criteria.", "rtk", byCommand: true));
    }

    [Fact]
    public void Winget_install_command_uses_the_exact_id()
    {
        var command = new UpdateCenter.Sources.WingetSource().InstallCommand("rtk-ai.rtk", null);
        Assert.Equal(["install", "--id", "rtk-ai.rtk", "--exact", "--source", "winget"], command.Arguments.Take(6));
        Assert.DoesNotContain("--version", command.Arguments);
        Assert.Contains("1.3.0", new UpdateCenter.Sources.WingetSource().InstallCommand("rtk-ai.rtk", "1.3.0").Arguments);
    }
}
