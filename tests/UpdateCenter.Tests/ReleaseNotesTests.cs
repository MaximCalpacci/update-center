using System.Xml.Linq;

namespace UpdateCenter.Tests;

public class ReleaseNotesTests
{
    private const string Sample = """
        # Changelog

        Intro text.

        ## [Unreleased]

        ### Added
        - Not released yet.

        ## [1.1.0] - 2026-12-20

        ### Added
        - Release notes, with `code`
          wrapped onto a second line.

        ### Fixed
        - A bug.

        ## [1.0.0] - 2026-12-09

        ### Added
        - First release.
        """;

    private static string RepoFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "UpdateCenter.slnx")))
            {
                return Path.Combine(dir.FullName, name);
            }
        }
        throw new FileNotFoundException("Repository root not found");
    }

    [Fact]
    public void Changelog_parses_versions_sections_and_wrapped_items()
    {
        var releases = ReleaseNotes.Parse(Sample.Replace("\n", "\r\n"));

        Assert.Equal(["1.1.0", "1.0.0"], releases.Select(r => r.Version));
        var latest = releases[0];
        Assert.Equal("2026-12-20", latest.Date);
        Assert.Equal(["Added", "Fixed"], latest.Sections.Select(s => s.Title));
        Assert.Equal("Release notes, with `code` wrapped onto a second line.", Assert.Single(latest.Sections[0].Items));
    }

    [Fact]
    public void Unseen_notes_are_the_releases_after_the_last_seen_one()
    {
        var releases = ReleaseNotes.Parse(Sample);

        Assert.Equal(["1.1.0"], ReleaseNotes.NewerThan(releases, "1.0.0", "1.1.0").Select(r => r.Version));
        Assert.Empty(ReleaseNotes.NewerThan(releases, "1.1.0", "1.1.0"));
        Assert.Equal(["1.1.0"], ReleaseNotes.NewerThan(releases, null, "1.1.0").Select(r => r.Version));
        Assert.Equal(["1.0.0"], ReleaseNotes.NewerThan(releases, "0.9.0", "1.0.0").Select(r => r.Version));
    }

    [Fact]
    public void Project_version_matches_the_newest_changelog_release()
    {
        var version = XDocument.Load(RepoFile(Path.Combine("src", "UpdateCenter", "UpdateCenter.csproj")))
            .Descendants("Version").Single().Value;
        var newest = ReleaseNotes.Parse(File.ReadAllText(RepoFile("CHANGELOG.md")))[0];

        Assert.Equal(version, newest.Version);
        Assert.NotNull(newest.Date);
        Assert.Equal(version, ReleaseNotes.AppVersion);
        Assert.Equal(version, ReleaseNotes.All[0].Version);
    }
}
