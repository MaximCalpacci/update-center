namespace UpdateCenter.Tests;

public class AutoUpdateTests
{
    private static PackageInfo Package(string source, string id, bool update = true, bool pinned = false) =>
        new(source, id, id, "1.0", update ? "2.0" : "1.0", update, pinned);

    [Fact]
    public void Only_allowlisted_updatable_packages_are_planned()
    {
        var packages = new[]
        {
            Package("winget", "yt-dlp.yt-dlp"),
            Package("winget", "Git.Git"),
            Package("npm", "typescript", update: false),
            Package("winget", "Helm.Helm", pinned: true),
            Package("npm", "npm"),
            Package("drivers", "PCI\\VEN_10EC"),
            Package("winget", "7zip.7zip"),
        };
        string[] allowlist = ["winget/YT-DLP.yt-dlp", "npm/typescript", "winget/Helm.Helm", "npm/npm", "drivers/PCI\\VEN_10EC", "winget/7zip.7zip"];

        var plan = AutoUpdater.Plan(packages, allowlist, p => p.Id == "7zip.7zip");

        Assert.Equal(["yt-dlp.yt-dlp"], plan.Update.Select(p => p.Id));
        Assert.Equal(["7zip.7zip"], plan.SkippedRunning.Select(p => p.Id));
    }

    [Fact]
    public void Pinned_protected_and_driver_packages_cannot_be_allowlisted()
    {
        Assert.NotNull(AutoUpdater.Refusal("winget", Package("winget", "Helm.Helm", pinned: true)));
        Assert.NotNull(AutoUpdater.Refusal("npm", Package("npm", "npm")));
        Assert.NotNull(AutoUpdater.Refusal("drivers", Package("drivers", "x")));
        Assert.Null(AutoUpdater.Refusal("winget", Package("winget", "yt-dlp.yt-dlp")));
    }
}
