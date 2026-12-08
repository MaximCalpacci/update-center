using NuGet.Versioning;

namespace UpdateCenter;

public static class Versions
{
    public static bool SameVersion(string a, string b) =>
        NuGetVersion.TryParse(a, out var left) && NuGetVersion.TryParse(b, out var right)
            ? left == right
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
