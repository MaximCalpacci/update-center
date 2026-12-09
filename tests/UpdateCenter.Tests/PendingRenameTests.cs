using System.Text.Json;

namespace UpdateCenter.Tests;

public class PendingRenameTests
{
    private static IReadOnlyList<PendingRename> Sample() =>
        PendingRenames.Parse(JsonSerializer.Deserialize<string[]>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "pending-file-renames.json")))!);

    [Fact]
    public void Pairs_are_read_and_prefixes_removed()
    {
        var pending = Sample();

        Assert.Equal(13, pending.Count);
        var spool = pending[0];
        Assert.Equal(@"C:\Windows\System32\spool\drivers\x64\3\New\MXDWDRV.DLL", spool.Source);
        Assert.Equal(@"C:\Windows\System32\spool\drivers\x64\3\MXDWDRV.DLL", spool.Target);

        var sevenZip = Assert.Single(pending, p => p.Source.EndsWith("7zFM.exe.tmp"));
        Assert.Equal(@"C:\Program Files\7-Zip\7zFM.exe", sevenZip.Target);

        var deleted = Assert.Single(pending, p => p.Source.EndsWith("7-zip.dll.old"));
        Assert.Null(deleted.Target);
    }

    [Theory]
    [InlineData(@"*1\??\C:\a.dll", @"C:\a.dll")]
    [InlineData(@"!\??\C:\a.dll", @"C:\a.dll")]
    [InlineData(@"*12!\??\C:\a.dll", @"C:\a.dll")]
    [InlineData(@"\??\C:\a.dll", @"C:\a.dll")]
    [InlineData(@"C:\a.dll", @"C:\a.dll")]
    [InlineData("", "")]
    public void Paths_are_normalised(string raw, string expected) => Assert.Equal(expected, PendingRenames.Normalize(raw));

    [Fact]
    public void For_matches_files_under_the_package_folder_only()
    {
        var pending = Sample();

        var sevenZip = PendingRenames.For(pending, @"C:\Program Files\7-Zip\");
        Assert.Equal(2, sevenZip.Count);
        Assert.Equal(2, PendingRenames.For(pending, @"C:\Program Files\7-Zip").Count);
        Assert.Empty(PendingRenames.For(pending, @"C:\Program Files\7-Zip-Old"));
        Assert.Empty(PendingRenames.For(pending, null));
        Assert.Empty(PendingRenames.For(pending, Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.Empty(PendingRenames.For(pending, @"C:\"));
    }

    [Fact]
    public void Finish_script_moves_and_deletes_and_quotes_paths()
    {
        var pending = new List<PendingRename>
        {
            new(@"C:\Tools\O'Neil\app.exe.tmp", @"C:\Tools\O'Neil\app.exe"),
            new(@"C:\Tools\O'Neil\old.dll", null),
        };

        var script = PendingRenames.FinishScript(pending, @"C:\Tools\O'Neil");

        Assert.Contains(@"Move-Item -LiteralPath 'C:\Tools\O''Neil\app.exe.tmp' -Destination 'C:\Tools\O''Neil\app.exe' -Force", script);
        Assert.Contains(@"Remove-Item -LiteralPath 'C:\Tools\O''Neil\old.dll' -Force", script);
        Assert.StartsWith("$ErrorActionPreference = 'Stop'", script);
    }

    [Fact]
    public void Finish_script_refuses_paths_outside_the_folder()
    {
        var escape = new List<PendingRename> { new(@"C:\Tools\a\x.tmp", @"C:\Windows\System32\x.dll") };
        Assert.Throws<InvalidOperationException>(() => PendingRenames.FinishScript(escape, @"C:\Tools\a"));

        var dots = new List<PendingRename> { new(@"C:\Tools\a\..\b\x.tmp", @"C:\Tools\a\x.dll") };
        Assert.Throws<InvalidOperationException>(() => PendingRenames.FinishScript(dots, @"C:\Tools\a"));
    }

    [Fact]
    public void Program_files_needs_admin_and_the_user_profile_does_not()
    {
        Assert.True(PendingRenames.NeedsAdmin(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip")));
        Assert.False(PendingRenames.NeedsAdmin(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "x")));
    }

    [Fact]
    public void Old_history_entries_without_the_flag_still_load()
    {
        var entry = JsonSerializer.Deserialize<HistoryEntry>(
            """{"at":"2026-12-08T10:00:00+00:00","action":"update","source":"winget","packageId":"7zip.7zip","title":"Update 7-Zip","succeeded":true,"exitCode":0,"log":[]}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.False(entry.RestartPending);
    }
}
