using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UpdateCenter;

// Target is null when Windows deletes Source at the next restart instead of moving it.
public sealed record PendingRename(string Source, string? Target);

public static partial class PendingRenames
{
    private const string SessionManager = @"SYSTEM\CurrentControlSet\Control\Session Manager";
    private static readonly string[] ValueNames = ["PendingFileRenameOperations", "PendingFileRenameOperations2"];

    public static IReadOnlyList<PendingRename> Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(SessionManager);
            var pending = new List<PendingRename>();
            foreach (var name in ValueNames)
            {
                pending.AddRange(Parse(key?.GetValue(name) as string[] ?? []));
            }
            return pending;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<PendingRename> Parse(string[] values)
    {
        var pairs = new List<PendingRename>();
        for (var i = 0; i + 1 < values.Length; i += 2)
        {
            var source = Normalize(values[i]);
            if (source.Length > 0)
            {
                var target = Normalize(values[i + 1]);
                pairs.Add(new PendingRename(source, target.Length == 0 ? null : target));
            }
        }
        return pairs;
    }

    internal static string Normalize(string path)
    {
        var text = Prefix().Replace(path.Trim(), "");
        return text.StartsWith(@"\??\", StringComparison.Ordinal) ? text[4..] : text;
    }

    public static IReadOnlyList<PendingRename> For(IReadOnlyList<PendingRename> pending, string? location)
    {
        if (string.IsNullOrWhiteSpace(location) || pending.Count == 0 || PackageInsights.IsTooBroad(location))
        {
            return [];
        }
        var root = Path.GetFullPath(location);
        root = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return pending.Where(p => IsUnder(p.Source, root) || (p.Target is { } target && IsUnder(target, root))).ToList();
    }

    public static bool IsUnder(string path, string root) => path.StartsWith(root, StringComparison.OrdinalIgnoreCase);

    // Does what Windows would do at the next restart, for one package folder only. Every path must sit under that folder.
    public static string FinishScript(IReadOnlyList<PendingRename> pending, string location)
    {
        var root = Path.GetFullPath(location);
        root = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var lines = new List<string> { "$ErrorActionPreference = 'Stop'" };
        foreach (var rename in pending)
        {
            if (!IsUnder(Path.GetFullPath(rename.Source), root) || (rename.Target is { } t && !IsUnder(Path.GetFullPath(t), root)))
            {
                throw new InvalidOperationException($"{rename.Source} is outside {location}.");
            }
            lines.Add(rename.Target is null
                ? $"if (Test-Path -LiteralPath {PowerShellScript.Literal(rename.Source)}) {{ Remove-Item -LiteralPath {PowerShellScript.Literal(rename.Source)} -Force; Write-Output {PowerShellScript.Literal($"deleted {rename.Source}")} }}"
                : $"Move-Item -LiteralPath {PowerShellScript.Literal(rename.Source)} -Destination {PowerShellScript.Literal(rename.Target)} -Force; Write-Output {PowerShellScript.Literal($"replaced {rename.Target}")}");
        }
        return string.Join('\n', lines);
    }

    public static bool NeedsAdmin(string location)
    {
        var full = Path.GetFullPath(location);
        return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows }
            .Select(Environment.GetFolderPath)
            .Where(f => f.Length > 0)
            .Any(f => IsUnder(full, f.EndsWith(Path.DirectorySeparatorChar) ? f : f + Path.DirectorySeparatorChar));
    }

    // Leading "*<n>" is a flag count some writers add, "!" means replace an existing file.
    [GeneratedRegex(@"^(\*\d+)?!?")]
    private static partial Regex Prefix();
}
