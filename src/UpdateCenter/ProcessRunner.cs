using System.Diagnostics;
using System.Text;

namespace UpdateCenter;

public sealed record ProcessResult(int ExitCode, string Output, string Error);

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(CommandSpec command, CancellationToken ct = default)
    {
        using var process = Start(command);
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        return new ProcessResult(process.ExitCode, await output, await error);
    }

    public static async Task<int> StreamAsync(CommandSpec command, Action<string> onLine, CancellationToken ct = default)
    {
        using var process = Start(command);
        await Task.WhenAll(
            Pump(process.StandardOutput, onLine, ct),
            Pump(process.StandardError, onLine, ct),
            process.WaitForExitAsync(ct));
        return process.ExitCode;
    }

    private static Process Start(CommandSpec command)
    {
        var info = new ProcessStartInfo(command.FileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in command.Arguments)
        {
            info.ArgumentList.Add(argument);
        }
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["NO_COLOR"] = "1";

        var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {command.FileName}");
        process.StandardInput.Close();
        return process;
    }

    private static async Task Pump(StreamReader reader, Action<string> onLine, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var visible = TextCleaner.LastSegment(line);
            if (!TextCleaner.IsProgressNoise(visible))
            {
                onLine(visible);
            }
        }
    }
}

public static class TextCleaner
{
    public static string LastSegment(string line)
    {
        var trimmed = line.TrimEnd('\r');
        var index = trimmed.LastIndexOf('\r');
        return index >= 0 ? trimmed[(index + 1)..] : trimmed;
    }

    public static bool IsProgressNoise(string line)
    {
        var text = line.Trim();
        if (text.Length == 0)
        {
            return true;
        }
        return text.All(c => c is '-' or '\\' or '|' or '/' or ' ' or '█' or '▒' or '░');
    }
}
