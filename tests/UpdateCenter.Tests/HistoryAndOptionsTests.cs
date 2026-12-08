namespace UpdateCenter.Tests;

public class HistoryAndOptionsTests
{
    private static HistoryEntry Entry(int n, int logLines = 1) =>
        new(DateTimeOffset.Now, "update", "npm", $"pkg{n}", $"Update pkg{n}", "1.0", "2.0", true, 0,
            Enumerable.Range(0, logLines).Select(i => $"line {i}").ToList());

    [Fact]
    public void History_survives_a_new_store_newest_first_and_keeps_the_log_tail()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uc-history-{Guid.NewGuid():N}", "history.json");
        try
        {
            new HistoryStore(path).Add(Entry(1));
            new HistoryStore(path).Add(Entry(2, logLines: 80));

            var all = new HistoryStore(path).All();
            Assert.Equal(["pkg2", "pkg1"], all.Select(e => e.PackageId));
            Assert.Equal(HistoryStore.MaxLogLines, all[0].Log.Count);
            Assert.Equal("line 79", all[0].Log[^1]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void History_keeps_only_the_newest_entries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uc-history-{Guid.NewGuid():N}", "history.json");
        try
        {
            var store = new HistoryStore(path);
            for (var i = 0; i < HistoryStore.MaxEntries + 5; i++)
            {
                store.Add(Entry(i));
            }

            var all = new HistoryStore(path).All();
            Assert.Equal(HistoryStore.MaxEntries, all.Count);
            Assert.Equal($"pkg{HistoryStore.MaxEntries + 4}", all[0].PackageId);
            Assert.Equal("pkg5", all[^1].PackageId);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(0.25, true)]
    [InlineData(0.01, false)]
    [InlineData(720, true)]
    [InlineData(-1, false)]
    [InlineData(0.001, false)]
    [InlineData(10_000, false)]
    [InlineData(double.NaN, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void Background_check_interval_is_off_or_within_range(double hours, bool valid)
    {
        var result = new BackgroundCheckOptionsValidator().Validate(null, new BackgroundCheckOptions { IntervalHours = hours });

        Assert.Equal(valid, result.Succeeded);
    }

    [Fact]
    public void Background_check_defaults_to_four_hours_when_not_configured()
    {
        Assert.Equal(4, new BackgroundCheckOptions().IntervalHours);
    }

    [Fact]
    public void Python_names_compare_without_case_dots_or_underscores()
    {
        Assert.Equal(PackageInsights.Normalize("uv", "Tree_Sitter.Python"), PackageInsights.Normalize("uv", "tree-sitter-python"));
        Assert.NotEqual(PackageInsights.Normalize("npm", "a_b"), PackageInsights.Normalize("npm", "a-b"));
    }

    [Fact]
    public void Packages_update_center_depends_on_cannot_be_deleted()
    {
        PackageInfo Winget(string id, string? location = null) => new("winget", id, id, "1", "1", false, Location: location);
        var major = Environment.Version.Major;

        Assert.NotNull(PackageInsights.ProtectedReason("winget", Winget($"Microsoft.DotNet.Runtime.{major}")));
        Assert.NotNull(PackageInsights.ProtectedReason("winget", Winget($"Microsoft.DotNet.SDK.{major}")));
        Assert.NotNull(PackageInsights.ProtectedReason("winget", Winget("Microsoft.AppInstaller")));
        Assert.NotNull(PackageInsights.ProtectedReason("winget", Winget("OpenJS.NodeJS.LTS")));
        Assert.NotNull(PackageInsights.ProtectedReason("winget", Winget("astral-sh.uv")));
        Assert.NotNull(PackageInsights.ProtectedReason("npm", new PackageInfo("npm", "npm", "npm", "1", "1", false)));
        Assert.NotNull(PackageInsights.ProtectedReason("winget", Winget("Some.App", AppContext.BaseDirectory)));
        Assert.Null(PackageInsights.ProtectedReason("winget", Winget($"Microsoft.DotNet.Runtime.{major - 4}")));
        Assert.Null(PackageInsights.ProtectedReason("winget", Winget("Git.Git", @"C:\Program Files\Git\")));
    }

    [Fact]
    public void Broad_folders_are_not_treated_as_a_package_location()
    {
        Assert.True(PackageInsights.IsTooBroad(@"C:\"));
        Assert.True(PackageInsights.IsTooBroad(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.False(PackageInsights.IsTooBroad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git")));
    }
}
