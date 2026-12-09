using System.Reflection;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace UpdateCenter;

public sealed record ReleaseSection(string Title, IReadOnlyList<string> Items);

public sealed record Release(string Version, string? Date, IReadOnlyList<ReleaseSection> Sections);

public static partial class ReleaseNotes
{
    private static readonly Lazy<IReadOnlyList<Release>> Embedded = new(() =>
    {
        using var stream = typeof(ReleaseNotes).Assembly.GetManifestResourceStream("CHANGELOG.md");
        return stream is null ? [] : Parse(new StreamReader(stream).ReadToEnd());
    });

    // The SDK appends "+<commit>" to the informational version.
    public static string AppVersion { get; } =
        (typeof(ReleaseNotes).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    public static IReadOnlyList<Release> All => Embedded.Value;

    public static IReadOnlyList<Release> Parse(string markdown)
    {
        var releases = new List<Release>();
        string? version = null, date = null, title = null;
        var sections = new List<ReleaseSection>();
        var items = new List<string>();

        void CloseSection()
        {
            if (title is not null && items.Count > 0)
            {
                sections.Add(new ReleaseSection(title, items.ToList()));
            }
            items.Clear();
        }

        void CloseRelease()
        {
            CloseSection();
            if (version is not null)
            {
                releases.Add(new Release(version, date, sections.ToList()));
            }
            sections.Clear();
            title = null;
        }

        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (Heading().Match(line) is { Success: true } heading)
            {
                CloseRelease();
                version = heading.Groups["version"].Value;
                date = heading.Groups["date"].Success ? heading.Groups["date"].Value : null;
            }
            else if (line.StartsWith("### ", StringComparison.Ordinal) && version is not null)
            {
                CloseSection();
                title = line[4..].Trim();
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) && title is not null)
            {
                items.Add(line[2..].Trim());
            }
            else if (line.StartsWith("  ", StringComparison.Ordinal) && items.Count > 0 && line.Trim().Length > 0)
            {
                items[^1] += " " + line.Trim();
            }
        }
        CloseRelease();
        return releases;
    }

    public static IReadOnlyList<Release> NewerThan(IReadOnlyList<Release> releases, string? lastSeen, string current)
    {
        var upTo = NuGetVersion.TryParse(current, out var c) ? c : null;
        var after = NuGetVersion.TryParse(lastSeen, out var s) ? s : null;
        var shown = releases.Where(r => NuGetVersion.TryParse(r.Version, out var v)
                && (upTo is null || v <= upTo)
                && (after is null || v > after))
            .ToList();
        // A first install has seen nothing; the whole history would be noise, so it gets the current release only.
        return after is null ? shown.Take(1).ToList() : shown;
    }

    [GeneratedRegex(@"^## \[(?<version>[0-9]+\.[0-9]+\.[0-9]+[0-9A-Za-z.+-]*)\](?: - (?<date>\d{4}-\d{2}-\d{2}))?")]
    private static partial Regex Heading();
}
