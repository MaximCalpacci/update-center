namespace UpdateCenter;

public sealed record PackageInfo(
    string Source,
    string Id,
    string Name,
    string Installed,
    string? Latest,
    bool UpdateAvailable,
    bool Pinned = false,
    string? Location = null,
    IReadOnlyList<string>? Commands = null,
    bool RestartPending = false,
    bool VersionUnknown = false);

public sealed record SourceResult(string Source, IReadOnlyList<PackageInfo> Packages, string? Error, DateTimeOffset CheckedAt, bool NotInstalled = false);

public sealed record CommandSpec(string FileName, IReadOnlyList<string> Arguments, bool Elevated = false, string? Display = null)
{
    public override string ToString() => Display ?? $"{FileName} {string.Join(' ', Arguments)}";
}

public sealed record SourceDetails(
    string? Description = null,
    string? Publisher = null,
    string? Homepage = null,
    string? ReleaseNotesUrl = null,
    string? License = null,
    IReadOnlyList<string>? Dependencies = null)
{
    public static readonly SourceDetails Empty = new();
}

public sealed record PackageDetails(
    string Source,
    string Id,
    string? Location,
    long? SizeBytes,
    bool? OnPath,
    IReadOnlyList<string> Commands,
    SourceDetails Metadata,
    IReadOnlyList<string> UsedBy,
    bool UsedByComplete,
    IReadOnlyList<RunningProcess> Running,
    string? ProtectedReason,
    IReadOnlyList<PendingRename> PendingFiles);

public sealed record RunningProcess(int Pid, string Name, string Path);
