using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace UpdateCenter.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"uc-appupdate-{Guid.NewGuid():N}");
    private readonly SettingsStore _settings;

    public AppUpdateTests()
    {
        _settings = new SettingsStore(Path.Combine(_folder, "settings.json"));
        _settings.Update(s => s with { Notifications = false });
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private AppUpdater Updater(FakeClient client) =>
        new(client, _settings, new Notifier(_settings, NullLogger<Notifier>.Instance),
            Options.Create(new BackgroundCheckOptions()), NullLogger<AppUpdater>.Instance);

    [Fact]
    public async Task A_copy_not_installed_by_setup_never_checks()
    {
        var client = new FakeClient { IsInstalled = false, Next = "9.9.9" };
        var updater = Updater(client);

        var status = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(AppUpdateStates.Unavailable, status.State);
        Assert.Equal(0, client.Checks);
        Assert.NotNull(updater.Apply(jobsRunning: false));
    }

    [Fact]
    public async Task A_downloaded_version_waits_for_a_restart()
    {
        var client = new FakeClient { Next = "2.0.1" };
        var updater = Updater(client);

        var status = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(AppUpdateStates.Ready, status.State);
        Assert.Equal("2.0.1", status.Available);
        Assert.NotNull(status.CheckedAt);
    }

    [Fact]
    public async Task No_new_version_is_up_to_date()
    {
        var updater = Updater(new FakeClient());

        Assert.Equal(AppUpdateStates.Idle, (await updater.CheckAsync(CancellationToken.None)).State);
    }

    [Fact]
    public async Task Turning_updates_off_stops_checking()
    {
        _settings.Apply(new SettingsPatch(AppUpdates: false));
        var client = new FakeClient { Next = "2.0.1" };

        var status = await Updater(client).CheckAsync(CancellationToken.None);

        Assert.Equal(AppUpdateStates.Off, status.State);
        Assert.Equal(0, client.Checks);
    }

    [Fact]
    public async Task A_failed_check_keeps_the_reason()
    {
        var updater = Updater(new FakeClient { Error = new HttpRequestException("GitHub did not answer") });

        var status = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(AppUpdateStates.Failed, status.State);
        Assert.Equal("GitHub did not answer", status.Error);
    }

    [Fact]
    public async Task Restart_waits_for_running_jobs()
    {
        var client = new FakeClient { Next = "2.0.1" };
        var updater = Updater(client);
        await updater.CheckAsync(CancellationToken.None);

        Assert.NotNull(updater.Apply(jobsRunning: true));
        Assert.Equal(0, client.Applied);
        Assert.Null(updater.Apply(jobsRunning: false));
        Assert.Equal(1, client.Applied);
    }

    [Fact]
    public async Task A_ready_update_is_not_downloaded_again()
    {
        var client = new FakeClient { Next = "2.0.1" };
        var updater = Updater(client);
        await updater.CheckAsync(CancellationToken.None);

        await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(1, client.Checks);
    }

    [Fact]
    public async Task A_cancelled_check_does_not_stay_checking()
    {
        using var cancel = new CancellationTokenSource();
        var updater = Updater(new FakeClient { OnDownload = () => cancel.Cancel(), Error = new OperationCanceledException() });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.CheckAsync(cancel.Token));

        Assert.Equal(AppUpdateStates.Idle, updater.Status.State);
    }

    [Fact]
    public async Task Restart_is_applied_once()
    {
        var client = new FakeClient { Next = "2.0.1" };
        var updater = Updater(client);
        await updater.CheckAsync(CancellationToken.None);

        Assert.Null(updater.Apply(jobsRunning: false));
        Assert.NotNull(updater.Apply(jobsRunning: false));
        Assert.Equal(1, client.Applied);
        Assert.Equal(AppUpdateStates.Restarting, updater.Status.State);
    }

    [Fact]
    public void Updates_turned_off_show_as_off_before_the_first_check()
    {
        _settings.Apply(new SettingsPatch(AppUpdates: false));

        Assert.Equal(AppUpdateStates.Off, Updater(new FakeClient()).Status.State);
    }

    [Fact]
    public void Settings_saved_before_app_updates_existed_still_load_with_updates_on()
    {
        var path = Path.Combine(_folder, "old", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{ "notifications": false, "autoUpdate": ["npm/typescript"], "lastSeenVersion": "1.2.0" }""");

        var settings = new SettingsStore(path).Current;

        Assert.True(settings.AppUpdates);
        Assert.True(settings.StartWithWindows);
        Assert.Null(settings.Window);
        Assert.False(settings.Notifications);
        Assert.Equal(["npm/typescript"], settings.AutoUpdate);
    }

    [Fact]
    public void Window_placement_survives_a_restart()
    {
        var path = Path.Combine(_folder, "window", "settings.json");
        new SettingsStore(path).Update(s => s with { Window = new WindowPlacement(10, 20, 1200, 800, true) });

        Assert.Equal(new WindowPlacement(10, 20, 1200, 800, true), new SettingsStore(path).Current.Window);
    }

    [Fact]
    public void Start_with_windows_can_be_turned_off_and_stays_off()
    {
        var path = Path.Combine(_folder, "autostart", "settings.json");
        new SettingsStore(path).Apply(new SettingsPatch(StartWithWindows: false));
        new SettingsStore(path).Apply(new SettingsPatch(Notifications: false));

        Assert.False(new SettingsStore(path).Current.StartWithWindows);
    }

    [Fact]
    public void Autostart_starts_the_installed_exe_in_the_tray()
    {
        Assert.Equal("\"C:\\Users\\me\\AppData\\Local\\UpdateCenter\\current\\UpdateCenter.exe\" --no-browser",
            Autostart.Command(@"C:\Users\me\AppData\Local\UpdateCenter\current\UpdateCenter.exe"));
    }

    private sealed class FakeClient : IAppUpdateClient
    {
        public bool IsInstalled { get; init; } = true;
        public string? Next { get; init; }
        public Exception? Error { get; init; }
        public Action? OnDownload { get; init; }
        public int Checks { get; private set; }
        public int Applied { get; private set; }

        public Task<string?> DownloadNewestAsync(CancellationToken ct)
        {
            Checks++;
            OnDownload?.Invoke();
            return Error is null ? Task.FromResult(Next) : Task.FromException<string?>(Error);
        }

        public void ApplyAndRestart() => Applied++;
    }
}
