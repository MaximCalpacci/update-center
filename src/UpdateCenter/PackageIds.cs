using System.Text.RegularExpressions;

namespace UpdateCenter;

public static partial class PackageIds
{
    public static bool IsValid(string source, string? id) =>
        !string.IsNullOrEmpty(id) && source switch
        {
            "winget" => Winget().IsMatch(id),
            "msstore" => Msstore().IsMatch(id),
            "npm" or "pnpm" => Npm().IsMatch(id),
            "pipx" or "uv" or "cargo" or "dotnet" or "psmodule" => Registry().IsMatch(id),
            "rustup" => Toolchain().IsMatch(id),
            _ => false,
        };

    public static bool IsValidVersion(string? version) => version is not null && Version().IsMatch(version);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_-]{0,127}$")]
    private static partial Regex Winget();

    [GeneratedRegex(@"^[A-Za-z0-9]{12}$")]
    private static partial Regex Msstore();

    [GeneratedRegex(@"^(@[a-z0-9-~][a-z0-9-._~]*/)?[a-z0-9-~][a-z0-9-._~]*$")]
    private static partial Regex Npm();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex Registry();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,99}$")]
    private static partial Regex Toolchain();

    [GeneratedRegex(@"^[A-Za-z0-9.+_-]{1,64}$")]
    private static partial Regex Version();
}
