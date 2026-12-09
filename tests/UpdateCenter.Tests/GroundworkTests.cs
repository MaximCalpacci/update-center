using System.Text;

namespace UpdateCenter.Tests;

public class GroundworkTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"uc-settings-{Guid.NewGuid():N}", "settings.json");

    [Fact]
    public void Settings_survive_a_new_store_and_start_with_defaults()
    {
        var path = TempFile();
        try
        {
            var fresh = new SettingsStore(path).Current;
            Assert.True(fresh.Notifications);
            Assert.Empty(fresh.AutoUpdate);

            new SettingsStore(path).Apply(new SettingsPatch(Notifications: false, AutoUpdate: ["winget/yt-dlp.yt-dlp", "winget/yt-dlp.yt-dlp"]));

            var loaded = new SettingsStore(path).Current;
            Assert.False(loaded.Notifications);
            Assert.Equal(["winget/yt-dlp.yt-dlp"], loaded.AutoUpdate);
            Assert.Empty(loaded.IgnoredTools);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void A_partial_patch_keeps_the_other_settings()
    {
        var path = TempFile();
        try
        {
            var store = new SettingsStore(path);
            store.Apply(new SettingsPatch(IgnoredTools: ["claude.exe"]));
            var after = store.Apply(new SettingsPatch(Notifications: false));

            Assert.Equal(["claude.exe"], after.IgnoredTools);
            Assert.False(after.Notifications);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void A_corrupt_settings_file_is_kept_aside_and_defaults_are_used()
    {
        var path = TempFile();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ not json");

            Assert.True(new SettingsStore(path).Current.Notifications);
            Assert.Equal("{ not json", File.ReadAllText(path + ".corrupt"));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Theory]
    [InlineData("winget/yt-dlp.yt-dlp", true)]
    [InlineData("npm/@scope/tool", true)]
    [InlineData("Winget/x", false)]
    [InlineData("winget/", false)]
    [InlineData("winget/a b", false)]
    [InlineData("no-slash", false)]
    public void Settings_package_keys_are_validated(string key, bool valid)
    {
        Assert.Equal(valid, SettingsStore.IsPackageKey(key));
        Assert.Equal(valid, SettingsStore.Validate(new SettingsPatch(AutoUpdate: [key])) is null);
    }

    [Theory]
    [InlineData("claude.exe", true)]
    [InlineData("..\\evil", false)]
    [InlineData("a|b", false)]
    public void Ignored_tool_names_are_validated(string name, bool valid) =>
        Assert.Equal(valid, SettingsStore.Validate(new SettingsPatch(IgnoredTools: [name])) is null);

    [Theory]
    [InlineData("winget", "Git.Git", true)]
    [InlineData("winget", "Microsoft.VisualStudioCode", true)]
    [InlineData("winget", "a&calc", false)]
    [InlineData("winget", "a|b", false)]
    [InlineData("winget", "\"x\"", false)]
    [InlineData("winget", "-h", false)]
    [InlineData("msstore", "9NBLGGH5R558", true)]
    [InlineData("msstore", "9NBLGGH5R55", false)]
    [InlineData("npm", "@biomejs/biome", true)]
    [InlineData("npm", "typescript", true)]
    [InlineData("pnpm", "a&calc", false)]
    [InlineData("npm", "TypeScript", false)]
    [InlineData("pipx", "graphifyy", true)]
    [InlineData("cargo", "cargo-update", true)]
    [InlineData("dotnet", "dotnet-ef", true)]
    [InlineData("dotnet", "x;y", false)]
    [InlineData("rustup", "stable-x86_64-pc-windows-msvc", true)]
    [InlineData("rustup", "Stable", false)]
    [InlineData("unknown", "x", false)]
    [InlineData("winget", "", false)]
    public void Package_ids_are_checked_per_source(string source, string id, bool valid) =>
        Assert.Equal(valid, PackageIds.IsValid(source, id));

    [Theory]
    [InlineData("1.2.3", true)]
    [InlineData("2026.12.06", true)]
    [InlineData("1.0.0-beta+1", true)]
    [InlineData("1.0 & calc", false)]
    [InlineData("", false)]
    public void Versions_are_checked(string version, bool valid) =>
        Assert.Equal(valid, PackageIds.IsValidVersion(version));

    [Fact]
    public void PowerShell_scripts_are_passed_encoded_and_literals_are_quoted()
    {
        var script = "Move-Item -LiteralPath 'C:\\a b' -Destination 'C:\\c'";
        var command = PowerShellScript.Elevated(script, "finish pending files");

        Assert.True(command.Elevated);
        Assert.Equal("powershell.exe", command.FileName);
        Assert.Equal("-EncodedCommand", command.Arguments[^2]);
        Assert.Equal(script, Encoding.Unicode.GetString(Convert.FromBase64String(command.Arguments[^1])));
        Assert.Equal("finish pending files", command.ToString());
        Assert.False(PowerShellScript.Run("Get-Date").Elevated);

        Assert.Equal("'it''s'", PowerShellScript.Literal("it's"));
        Assert.Equal("'a\u2019\u2019b'", PowerShellScript.Literal("a\u2019b"));
    }
}
