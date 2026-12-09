namespace UpdateCenter.Tests;

public class NotifierTests
{
    private static PackageInfo Update(string id, string latest) => new("winget", id, id, "1.0", latest, true);

    [Fact]
    public void Only_updates_not_announced_before_are_new()
    {
        var current = new[] { Update("Git.Git", "2.50"), Update("yt-dlp.yt-dlp", "2026.12.06") };

        Assert.Equal(2, Notifier.NewUpdates([], current).Count);
        Assert.Equal(["yt-dlp.yt-dlp"], Notifier.NewUpdates(["winget/Git.Git@2.50"], current).Select(p => p.Id));
        Assert.Empty(Notifier.NewUpdates(["winget/git.git@2.50", "winget/yt-dlp.yt-dlp@2026.12.06"], current));
    }

    [Fact]
    public void A_newer_version_of_an_announced_package_is_new_again()
    {
        var current = new[] { Update("Git.Git", "2.51") };

        Assert.Single(Notifier.NewUpdates(["winget/Git.Git@2.50"], current));
    }

    [Theory]
    [InlineData(new[] { "yt-dlp" }, "yt-dlp")]
    [InlineData(new[] { "yt-dlp", "Git" }, "yt-dlp and Git")]
    [InlineData(new[] { "yt-dlp", "Git", "Node.js" }, "yt-dlp, Git and Node.js")]
    [InlineData(new[] { "yt-dlp", "Git", "Node.js", "7-Zip" }, "yt-dlp, Git, Node.js and 1 more")]
    public void Toast_text_names_at_most_three_packages(string[] names, string expected) =>
        Assert.Equal(expected, Notifier.Names(names));

    [Fact]
    public void Notified_keys_are_trimmed_to_the_updates_still_waiting()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uc-notify-{Guid.NewGuid():N}", "settings.json");
        try
        {
            var settings = new SettingsStore(path);
            settings.Apply(new SettingsPatch(Notifications: false));
            var notifier = new Notifier(settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<Notifier>.Instance);

            notifier.NotifyUpdates([Update("Git.Git", "2.50"), Update("yt-dlp.yt-dlp", "2026.12.06")]);
            notifier.NotifyUpdates([Update("yt-dlp.yt-dlp", "2026.12.06")]);

            Assert.Equal(["winget/yt-dlp.yt-dlp@2026.12.06"], new SettingsStore(path).Current.NotifiedUpdates);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
