namespace UpdateCenter;

public sealed record PackageInfo(
    string Source,
    string Id,
    string Name,
    string Installed,
    string? Latest,
    bool UpdateAvailable,
    bool Pinned = false);

public sealed record SourceResult(string Source, IReadOnlyList<PackageInfo> Packages, string? Error);

public sealed record CommandSpec(string FileName, IReadOnlyList<string> Arguments)
{
    public override string ToString() => $"{FileName} {string.Join(' ', Arguments)}";
}
