using System.Text;

namespace UpdateCenter;

public static class PowerShellScript
{
    public static CommandSpec Run(string script, string? display = null) =>
        new("powershell.exe", Arguments(script), Display: display);

    public static CommandSpec Elevated(string script, string? display = null) =>
        new("powershell.exe", Arguments(script), Elevated: true, Display: display);

    // -EncodedCommand keeps script text off the command line, so nothing in it is parsed as an argument.
    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    public static string Literal(string value) =>
        "'" + value.Replace("'", "''").Replace("‘", "‘‘").Replace("’", "’’")
            .Replace("‚", "‚‚").Replace("‛", "‛‛") + "'";

    private static string[] Arguments(string script) =>
        ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Encode(script)];
}
