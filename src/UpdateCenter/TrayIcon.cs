using System.Drawing;
using System.Windows.Forms;
using UpdateCenter.Jobs;

namespace UpdateCenter;

// Runs a WinForms message loop on its own STA thread so the web host keeps its normal threads.
public sealed class TrayIcon(
    PackageCatalog catalog,
    SettingsStore settings,
    AppWindow window,
    AppUpdater appUpdater,
    UpdateJobQueue jobs,
    IHostApplicationLifetime lifetime,
    ILogger<TrayIcon> logger) : IHostedService
{
    private Thread? _thread;
    private TrayContext? _context;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            try
            {
                _context = new TrayContext(catalog, settings, window, appUpdater, jobs, lifetime, logger);
                ready.Set();
                Application.Run(_context);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The tray icon stopped");
                ready.Set();
            }
        })
        {
            IsBackground = true,
            Name = "Tray icon",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10), cancellationToken);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _context?.Close();
        _thread?.Join(TimeSpan.FromSeconds(5));
        return Task.CompletedTask;
    }

    private sealed class TrayContext : ApplicationContext
    {
        private readonly PackageCatalog _catalog;
        private readonly SettingsStore _settings;
        private readonly AppUpdater _appUpdater;
        private readonly UpdateJobQueue _jobs;
        private readonly ILogger _logger;
        private readonly bool _webView;
        private readonly ToolStripMenuItem _restart;
        private MainWindow? _window;
        private readonly Control _invoker = new();
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _notifications;
        private readonly Icon _plain;
        private readonly Icon _updates;

        public TrayContext(PackageCatalog catalog, SettingsStore settings, AppWindow window, AppUpdater appUpdater, UpdateJobQueue jobs,
            IHostApplicationLifetime lifetime, ILogger logger)
        {
            _catalog = catalog;
            _settings = settings;
            _appUpdater = appUpdater;
            _jobs = jobs;
            _logger = logger;
            _webView = AppWindow.RuntimeAvailable();
            _invoker.CreateControl();
            _plain = LoadIcon("tray.ico");
            _updates = LoadIcon("tray-updates.ico");

            _notifications = new ToolStripMenuItem("Notifications") { CheckOnClick = true, Checked = settings.Current.Notifications };
            _notifications.CheckedChanged += (_, _) =>
            {
                if (_notifications.Checked != _settings.Current.Notifications)
                {
                    _settings.Apply(new SettingsPatch(Notifications: _notifications.Checked));
                }
            };

            var menu = new ContextMenuStrip();
            var open = new ToolStripMenuItem("Open Update Center", null, (_, _) => window.Open()) { Font = new Font(menu.Font, FontStyle.Bold) };
            menu.Items.Add(open);
            _restart = new ToolStripMenuItem("Restart to update", null, (_, _) => Restart()) { Visible = false };
            menu.Items.Add(_restart);
            menu.Items.Add(new ToolStripMenuItem("Check for updates", null, (_, _) => _ = CheckAsync()));
            menu.Items.Add(_notifications);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Quit", null, (_, _) => lifetime.StopApplication()));

            _icon = new NotifyIcon { Icon = _plain, Text = "Update Center", ContextMenuStrip = menu, Visible = true };
            if (_webView)
            {
                window.Attach(() => Post(ShowWindow));
            }
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && window.UsesWindow)
                {
                    window.Open();
                }
            };
            _icon.DoubleClick += (_, _) =>
            {
                if (!window.UsesWindow)
                {
                    window.Open();
                }
            };

            catalog.SourceRefreshed += OnRefreshed;
            settings.Changed += OnSettingsChanged;
            appUpdater.Changed += OnAppUpdateChanged;
            OnRefreshed("");
            OnAppUpdateChanged(appUpdater.Status);
        }

        public void Close() => Post(ExitThread);

        protected override void ExitThreadCore()
        {
            _catalog.SourceRefreshed -= OnRefreshed;
            _settings.Changed -= OnSettingsChanged;
            _appUpdater.Changed -= OnAppUpdateChanged;
            if (_window is not null)
            {
                if (_window.Visible)
                {
                    _window.SavePlacement();
                }
                _window.Dispose();
            }
            _icon.Visible = false;
            _icon.Dispose();
            _plain.Dispose();
            _updates.Dispose();
            _invoker.Dispose();
            base.ExitThreadCore();
        }

        private async Task CheckAsync()
        {
            Post(() => _icon.Text = "Update Center: checking...");
            try
            {
                await _catalog.GetAsync(true, CancellationToken.None);
            }
            catch (Exception)
            {
                OnRefreshed("");
            }
        }

        private void OnRefreshed(string _)
        {
            var updates = _catalog.Snapshot().Sum(r => r.Packages.Count(p => p.UpdateAvailable && !p.Pinned));
            Post(() =>
            {
                _icon.Text = !_catalog.IsLoaded ? "Update Center: loading..."
                    : updates == 0 ? "Update Center: up to date"
                    : $"Update Center: {updates} update{(updates == 1 ? "" : "s")}";
                _icon.Icon = updates > 0 ? _updates : _plain;
            });
        }

        private void ShowWindow()
        {
            try
            {
                if (_window?.Broken == true)
                {
                    Browser.Open();
                    return;
                }
                _window ??= new MainWindow(_settings, LoadIcon("app.ico", SystemInformation.IconSize));
                _window.Bring();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The window could not open, using the browser");
                Browser.Open();
            }
        }

        private void Restart()
        {
            if (_appUpdater.Apply(_jobs.IsBusy, TimeSpan.FromMilliseconds(100)) is { } refusal)
            {
                _icon.ShowBalloonTip(5000, "Update Center", refusal, ToolTipIcon.Info);
            }
        }

        private void OnAppUpdateChanged(AppUpdateStatus status) => Post(() =>
        {
            _restart.Visible = status.State == AppUpdateStates.Ready;
            _restart.Text = $"Restart to update to {status.Available}";
        });

        private void OnSettingsChanged(AppSettings next) => Post(() => _notifications.Checked = next.Notifications);

        private void Post(Action action)
        {
            if (_invoker.IsHandleCreated && !_invoker.IsDisposed)
            {
                _invoker.BeginInvoke(action);
            }
        }

        private static Icon LoadIcon(string name) => LoadIcon(name, SystemInformation.SmallIconSize);

        private static Icon LoadIcon(string name, Size size)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", name);
            return File.Exists(path) ? new Icon(path, size) : (Icon)SystemIcons.Application.Clone();
        }
    }
}
