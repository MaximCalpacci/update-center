using Microsoft.Win32;

namespace UpdateCenter;

public sealed record PathEntry(string Scope, int Index, string Raw, string Expanded, bool Exists);

public sealed record PathValue(string Scope, string Raw, bool Expandable);

public sealed record PathIssue(string Kind, string Scope, int Index, string Message);

public static class PathReader
{
    public const string User = "User";
    public const string Machine = "Machine";
    public const string MachineKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public static bool IsScope(string? scope) => scope is User or Machine;

    public static PathValue ReadRaw(string scope)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new PathValue(scope, "", true);
        }
        using var key = scope == User ? Registry.CurrentUser.OpenSubKey("Environment") : Registry.LocalMachine.OpenSubKey(MachineKey);
        if (key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)
        {
            return new PathValue(scope, "", true);
        }
        return new PathValue(scope, raw, key.GetValueKind("Path") != RegistryValueKind.String);
    }

    // Windows builds a process's PATH as Machine then User, so that is the search order.
    public static IReadOnlyList<PathEntry> ReadAll() => [.. Entries(ReadRaw(Machine)), .. Entries(ReadRaw(User))];

    public static IReadOnlyList<PathEntry> Entries(PathValue value, Func<string, bool>? exists = null)
    {
        exists ??= Directory.Exists;
        if (value.Raw.Length == 0)
        {
            return [];
        }
        return value.Raw.Split(';')
            .Select((raw, index) =>
            {
                var expanded = Expand(raw);
                return new PathEntry(value.Scope, index, raw, expanded, expanded.Length > 0 && SafeExists(exists, expanded));
            })
            .ToList();
    }

    public static string Expand(string raw) => Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"').Trim());

    public static string Normalize(string expanded) => expanded.TrimEnd('\\', '/').ToLowerInvariant();

    public static string Join(IEnumerable<string> raws) => string.Join(';', raws);

    private static bool SafeExists(Func<string, bool> exists, string path)
    {
        try
        {
            return exists(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}

public static class PathHealth
{
    public static IReadOnlyList<PathIssue> Analyze(IReadOnlyList<PathEntry> entries, Func<string, IEnumerable<string>>? commandsIn = null)
    {
        var issues = new List<PathIssue>();
        var firstInScope = new Dictionary<(string, string), PathEntry>();
        var machine = entries.Where(e => e.Scope == PathReader.Machine && e.Expanded.Length > 0)
            .Select(e => PathReader.Normalize(e.Expanded)).ToHashSet();

        foreach (var entry in entries)
        {
            var trimmed = entry.Raw.Trim();
            if (trimmed.Length == 0 || trimmed.Trim('"').Trim().Length == 0)
            {
                issues.Add(new PathIssue("empty", entry.Scope, entry.Index, "Empty entry"));
                continue;
            }
            if (trimmed.Contains('"'))
            {
                issues.Add(new PathIssue("empty", entry.Scope, entry.Index, "Has quotes; Windows does not remove them from PATH entries"));
            }

            var key = PathReader.Normalize(entry.Expanded);
            if (firstInScope.TryGetValue((entry.Scope, key), out var first))
            {
                issues.Add(new PathIssue("duplicate", entry.Scope, entry.Index, $"Same folder as entry {first.Index + 1}"));
                continue;
            }
            firstInScope[(entry.Scope, key)] = entry;

            if (!entry.Exists)
            {
                issues.Add(new PathIssue("missing", entry.Scope, entry.Index, "Folder does not exist"));
            }
            else if (entry.Scope == PathReader.User && machine.Contains(key))
            {
                issues.Add(new PathIssue("duplicate-across", entry.Scope, entry.Index, "Also in the Machine PATH, which is searched first"));
            }
        }

        if (commandsIn is not null)
        {
            issues.AddRange(Shadowed(entries, commandsIn));
        }
        return issues;
    }

    private static IEnumerable<PathIssue> Shadowed(IReadOnlyList<PathEntry> entries, Func<string, IEnumerable<string>> commandsIn)
    {
        var owner = new Dictionary<string, PathEntry>(StringComparer.OrdinalIgnoreCase);
        var seenFolders = new HashSet<string>();
        foreach (var entry in entries.Where(e => e.Exists))
        {
            if (!seenFolders.Add(PathReader.Normalize(entry.Expanded)))
            {
                continue;
            }
            var hidden = new List<string>();
            foreach (var command in commandsIn(entry.Expanded).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (owner.TryGetValue(command, out var winner))
                {
                    hidden.Add($"{command} (uses {winner.Expanded})");
                }
                else
                {
                    owner[command] = entry;
                }
            }
            if (hidden.Count > 0)
            {
                yield return new PathIssue("shadowed", entry.Scope, entry.Index,
                    $"Hidden by an earlier folder: {string.Join(", ", hidden.Take(5))}{(hidden.Count > 5 ? $" and {hidden.Count - 5} more" : "")}");
            }
        }
    }

    public static string? Remove(PathValue value, IReadOnlyCollection<int> removeIndexes)
    {
        var parts = value.Raw.Split(';');
        if (removeIndexes.Count == 0 || removeIndexes.Any(i => i < 0 || i >= parts.Length))
        {
            return null;
        }
        return PathReader.Join(parts.Where((_, index) => !removeIndexes.Contains(index)));
    }
}
