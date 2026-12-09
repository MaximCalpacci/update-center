using System.Diagnostics;

namespace UpdateCenter;

public static class Browser
{
    public const string Url = "http://127.0.0.1:5180";

    public static void Open(string url = Url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
