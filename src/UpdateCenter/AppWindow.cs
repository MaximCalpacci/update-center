using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace UpdateCenter;

public sealed class AppWindow(bool useBrowser)
{
    private Action? _show;

    public bool UsesWindow => !useBrowser && _show is not null;

    public void Attach(Action show) => _show = show;

    public void Open()
    {
        if (useBrowser || _show is null)
        {
            Browser.Open();
        }
        else
        {
            _show();
        }
    }

    public static bool RuntimeAvailable()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return false;
        }
    }
}

internal sealed class MainWindow : Form
{
    private static readonly string DataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpdateCenter", "WebView2");

    private const int DarkModeAttribute = 20;

    private readonly SettingsStore _settings;
    private bool _dark = true;
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(15, 17, 21) };

    public MainWindow(SettingsStore settings, Icon icon)
    {
        _settings = settings;
        Text = "Update Center";
        Icon = icon;
        MinimumSize = new Size(820, 560);
        Controls.Add(_view);
        Place(settings.Current.Window);
        Load += async (_, _) => await InitAsync();
    }

    public bool Broken { get; private set; }

    public void Bring()
    {
        if (!Visible)
        {
            Show();
        }
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
        Activate();
    }

    public void SavePlacement()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _settings.Update(s => s with { Window = new WindowPlacement(bounds.X, bounds.Y, bounds.Width, bounds.Height, WindowState == FormWindowState.Maximized) });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBar();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            SavePlacement();
            Hide();
        }
        base.OnFormClosing(e);
    }

    private async Task InitAsync()
    {
        try
        {
            await StartWebViewAsync();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Broken = true;
            Hide();
            Browser.Open();
        }
    }

    private async Task StartWebViewAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, DataFolder);
        await _view.EnsureCoreWebView2Async(environment);
        var core = _view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenOutside(e.Uri);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Browser.Url, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                OpenOutside(e.Uri);
            }
        };
        core.WebMessageReceived += (_, e) =>
        {
            if (!e.Source.StartsWith(Browser.Url, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            if (message.RootElement.ValueKind == JsonValueKind.Object
                && message.RootElement.TryGetProperty("theme", out var theme) && theme.ValueKind == JsonValueKind.String)
            {
                _dark = theme.GetString() != "light";
                ApplyTitleBar();
            }
        };
        _view.Source = new Uri(Browser.Url);
    }

    private void ApplyTitleBar()
    {
        var dark = _dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, DarkModeAttribute, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // Only web links leave the window: ShellExecute would also run any other protocol handler a page names.
    private static void OpenOutside(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp))
        {
            Browser.Open(parsed.AbsoluteUri);
        }
    }

    private void Place(WindowPlacement? saved)
    {
        var bounds = saved is null ? Rectangle.Empty : new Rectangle(saved.X, saved.Y, saved.Width, saved.Height);
        if (bounds.Width >= MinimumSize.Width && bounds.Height >= MinimumSize.Height
            && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(bounds)))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            WindowState = saved!.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            return;
        }
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1440, 900);
        Size = new Size(Math.Min(1360, area.Width - 80), Math.Min(880, area.Height - 80));
        StartPosition = FormStartPosition.CenterScreen;
    }
}

public sealed class SingleInstance : IDisposable
{
    private const string Prefix = @"Local\UpdateCenter";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle show)
    {
        _mutex = mutex;
        _show = show;
    }

    public static SingleInstance? Acquire()
    {
        var mutex = new Mutex(true, Prefix + ".Instance", out var created);
        if (!created)
        {
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + ".Show"));
    }

    public static void AskRunningToShow()
    {
        if (EventWaitHandle.TryOpenExisting(Prefix + ".Show", out var show))
        {
            using (show)
            {
                show.Set();
            }
        }
    }

    public void OnShowRequested(Action show) =>
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _wait?.Unregister(null);
        _show.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "UpdateCenter";

    public static string Command(string exePath) => $"\"{exePath}\" --no-browser";

    public static void Apply(bool enabled)
    {
        if (enabled)
        {
            Register();
        }
        else
        {
            Remove();
        }
    }

    public static void Register()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(Name, Command(Environment.ProcessPath!));
    }

    public static void Remove()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(Name, throwOnMissingValue: false);
    }
}
