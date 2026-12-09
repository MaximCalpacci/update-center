using System.Globalization;
using System.Text.RegularExpressions;

namespace UpdateCenter;

public sealed record PathBackup(string Name, string Scope, DateTimeOffset At, int Entries);

public sealed partial class PathWriter
{
    private readonly string _folder;

    public PathWriter() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UpdateCenter", "path-backups"))
    {
    }

    public PathWriter(string folder) => _folder = folder;

    public string Backup(PathValue value, DateTimeOffset? at = null)
    {
        Directory.CreateDirectory(_folder);
        var stamp = (at ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = $"{value.Scope.ToLowerInvariant()}-{stamp}.txt";
        for (var n = 2; File.Exists(Path.Combine(_folder, name)); n++)
        {
            name = $"{value.Scope.ToLowerInvariant()}-{stamp}-{n}.txt";
        }
        File.WriteAllText(Path.Combine(_folder, name), value.Raw);
        return name;
    }

    public IReadOnlyList<PathBackup> List()
    {
        if (!Directory.Exists(_folder))
        {
            return [];
        }
        return Directory.EnumerateFiles(_folder, "*.txt")
            .Select(Path.GetFileName)
            .OfType<string>()
            .Select(name => BackupName().Match(name) is { Success: true } m
                ? new PathBackup(name, m.Groups["scope"].Value == "user" ? PathReader.User : PathReader.Machine,
                    DateTimeOffset.ParseExact(m.Groups["stamp"].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal),
                    File.ReadAllText(Path.Combine(_folder, name)).Split(';').Length)
                : null)
            .OfType<PathBackup>()
            .OrderByDescending(b => b.At)
            .ToList();
    }

    public string? ReadBackup(string name) =>
        BackupName().IsMatch(name) && File.Exists(Path.Combine(_folder, name)) ? File.ReadAllText(Path.Combine(_folder, name)) : null;

    public static CommandSpec WriteCommand(string scope, string newRaw, bool expandable, string display)
    {
        var key = scope == PathReader.User ? @"HKCU:\Environment" : @"HKLM:\" + PathReader.MachineKey;
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            New-ItemProperty -Path {{PowerShellScript.Literal(key)}} -Name 'Path' -Value {{PowerShellScript.Literal(newRaw)}} -PropertyType {{(expandable ? "ExpandString" : "String")}} -Force | Out-Null
            Add-Type -Namespace UpdateCenter -Name Native -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);'
            $result = [UIntPtr]::Zero
            [void][UpdateCenter.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result)
            Write-Output {{PowerShellScript.Literal($"{scope} PATH saved ({newRaw.Split(';').Length} entries). Programs started from now on see it.")}}
            """;
        // Only the Machine value needs administrator rights; the broadcast tells Explorer and new terminals to reload.
        return scope == PathReader.Machine ? PowerShellScript.Elevated(script, display) : PowerShellScript.Run(script, display);
    }

    [GeneratedRegex(@"^(?<scope>user|machine)-(?<stamp>\d{8}-\d{6})(-\d+)?\.txt$")]
    private static partial Regex BackupName();
}
