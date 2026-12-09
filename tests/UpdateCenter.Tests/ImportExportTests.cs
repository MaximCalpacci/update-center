using System.Text.Json;
using UpdateCenter.Sources;

namespace UpdateCenter.Tests;

public class ImportExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<SourceResult> Catalog() =>
    [
        new("winget", [
            new("winget", "Git.Git", "Git", "2.50.0", "2.50.0", false),
            new("winget", "git.git", "Git (second entry)", "2.50.0", "2.50.0", false),
            new("winget", "Helm.Helm", "Helm", "3.17.0", "4.0.0", true, Pinned: true, Location: @"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\Helm"),
        ], null, Now),
        new("npm", [new("npm", "typescript", "typescript", "5.6.3", "5.9.2", true)], null, Now),
        new("pipx", [], "pipx is not installed or not on PATH", Now, NotInstalled: true),
        new("drivers", [new("drivers", @"PCI\VEN_10EC", "Realtek LAN", "10.74", null, false)], null, Now),
    ];

    private static IPackageSource? Find(string name) => name switch
    {
        "winget" => new WingetSource(),
        "npm" => new NpmSource(new HttpClient()),
        "drivers" => new DriverSource(),
        _ => null,
    };

    [Fact]
    public void Export_keeps_ids_versions_pins_and_auto_update_without_paths_or_drivers()
    {
        var file = ImportPlanner.Export(Catalog(), new AppSettings(AutoUpdate: ["npm/typescript"]), Now);

        Assert.Equal("update-center/1", file.Format);
        Assert.Equal(["Git.Git", "Helm.Helm", "typescript"], file.Packages.Select(p => p.Id));
        Assert.True(file.Packages.Single(p => p.Id == "Helm.Helm").Pinned);
        Assert.True(file.Packages.Single(p => p.Id == "typescript").AutoUpdate);
        var json = JsonSerializer.Serialize(file, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("WinGet", json);
        Assert.DoesNotContain(Environment.MachineName, json);
    }

    [Fact]
    public void Export_then_preview_on_the_same_pc_finds_everything_installed()
    {
        var file = ImportPlanner.Export(Catalog(), new AppSettings(), Now);

        Assert.All(ImportPlanner.Classify(file.Packages, Catalog()), i => Assert.Equal(ImportStatus.Same, i.Status));
    }

    [Fact]
    public void Preview_classifies_each_entry()
    {
        var exported = new List<ExportedPackage>
        {
            new("winget", "yt-dlp.yt-dlp", "yt-dlp", "2026.12.06"),
            new("winget", "Git.Git", "Git", "2.49.0"),
            new("npm", "typescript", "typescript", "5.6.3"),
            new("pipx", "graphifyy", "graphifyy", "0.9.1"),
            new("cargo", "ripgrep", "ripgrep", "16.0.0"),
            new("npm", "cowsay & calc", null, "1.0"),
            new("winget", "7zip.7zip", null, "1.0 & calc"),
            new("winget", "yt-dlp.yt-dlp", "duplicate", "1.0"),
        };

        var items = ImportPlanner.Classify(exported, Catalog());

        Assert.Equal(7, items.Count);
        Assert.Equal(ImportStatus.Missing, items.Single(i => i.Id == "yt-dlp.yt-dlp").Status);
        var git = items.Single(i => i.Id == "Git.Git");
        Assert.Equal((ImportStatus.Different, "2.50.0"), (git.Status, git.InstalledVersion));
        Assert.Equal(ImportStatus.Same, items.Single(i => i.Id == "typescript").Status);
        Assert.Equal(ImportStatus.SourceUnavailable, items.Single(i => i.Id == "graphifyy").Status);
        Assert.Equal(ImportStatus.SourceUnavailable, items.Single(i => i.Id == "ripgrep").Status);
        Assert.Equal(ImportStatus.Invalid, items.Single(i => i.Id == "cowsay & calc").Status);
        Assert.Equal(ImportStatus.Invalid, items.Single(i => i.Id == "7zip.7zip").Status);
    }

    [Fact]
    public void Plan_makes_one_job_per_source_with_pins_after_the_installs()
    {
        var choices = new List<ImportChoice>
        {
            new("winget", "yt-dlp.yt-dlp", "2026.12.06"),
            new("winget", "Kubernetes.kubectl", "1.37.4", Pinned: true),
            new("winget", "Git.Git", "2.49.0"),
            new("npm", "cowsay", "1.5.0"),
            new("drivers", "PCI\\VEN_10EC", null),
            new("pipx", "graphifyy", null),
        };

        var jobs = ImportPlanner.Plan(choices, Catalog(), Find, exactVersions: false, restorePins: true);

        Assert.Equal(["winget", "npm"], jobs.Select(j => j.Source));
        var winget = jobs[0];
        Assert.Equal(["yt-dlp.yt-dlp", "Kubernetes.kubectl"], winget.Ids);
        Assert.Equal(3, winget.Commands.Count);
        Assert.Equal("install", winget.Commands[0].Arguments[0]);
        Assert.DoesNotContain("--version", winget.Commands[0].Arguments);
        Assert.Equal(["pin", "add", "--id", "Kubernetes.kubectl"], winget.Commands[2].Arguments.Take(4));
        Assert.Equal(["/d", "/c", "npm", "install", "-g", "cowsay"], jobs[1].Commands.Single().Arguments);
    }

    [Fact]
    public void Exact_versions_and_no_pins_when_asked()
    {
        var choices = new List<ImportChoice> { new("winget", "Kubernetes.kubectl", "1.37.4", Pinned: true) };

        var job = Assert.Single(ImportPlanner.Plan(choices, Catalog(), Find, exactVersions: true, restorePins: false));

        var command = Assert.Single(job.Commands);
        Assert.Contains("1.37.4", command.Arguments);
    }
}
