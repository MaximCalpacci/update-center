using Microsoft.Extensions.Options;
using Velopack;
using Velopack.Sources;

namespace UpdateCenter;

public interface IAppUpdateClient
{
    bool IsInstalled { get; }

    Task<string?> DownloadNewestAsync(CancellationToken ct);

    void ApplyAndRestart();
}

public sealed class VelopackUpdateClient : IAppUpdateClient
{
    public const string RepoUrl = "https://github.com/MaximCalpacci/update-center";
    public const string FeedVariable = "UPDATECENTER_FEED";

    private readonly UpdateManager _manager;
    private UpdateInfo? _ready;

    public VelopackUpdateClient()
    {
        // A local folder or URL in UPDATECENTER_FEED stands in for GitHub when testing a release before it is published.
        var feed = Environment.GetEnvironmentVariable(FeedVariable);
        _manager = string.IsNullOrWhiteSpace(feed)
            ? new UpdateManager(new GithubSource(RepoUrl, null, false))
            : new UpdateManager(feed);
    }

    public bool IsInstalled => _manager.IsInstalled;

    public async Task<string?> DownloadNewestAsync(CancellationToken ct)
    {
        var info = await _manager.CheckForUpdatesAsync();
        if (info is null)
        {
            return null;
        }
        await _manager.DownloadUpdatesAsync(info, null, ct);
        _ready = info;
        return info.TargetFullRelease.Version.ToString();
    }

    public void ApplyAndRestart()
    {
        if (_ready is not null)
        {
            _manager.ApplyUpdatesAndRestart(_ready);
        }
    }
}

public static class AppUpdateStates
{
    public const string Unavailable = "unavailable";
    public const string Off = "off";
    public const string Idle = "idle";
    public const string Checking = "checking";
    public const string Ready = "ready";
    public const string Restarting = "restarting";
    public const string Failed = "failed";
}

public sealed record AppUpdateStatus(string State, string Current, string? Available = null, DateTimeOffset? CheckedAt = null, string? Error = null);

public sealed class AppUpdater(
    IAppUpdateClient client,
    SettingsStore settings,
    Notifier notifier,
    IOptions<BackgroundCheckOptions> options,
    ILogger<AppUpdater> logger) : BackgroundService
{
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppUpdateStatus _status = new(
        !client.IsInstalled ? AppUpdateStates.Unavailable : settings.Current.AppUpdates ? AppUpdateStates.Idle : AppUpdateStates.Off,
        ReleaseNotes.AppVersion);
    private int _applying;

    public AppUpdateStatus Status => _status;

    public event Action<AppUpdateStatus>? Changed;

    public async Task<AppUpdateStatus> CheckAsync(CancellationToken ct)
    {
        if (!client.IsInstalled)
        {
            return _status;
        }
        if (_status.State is AppUpdateStates.Ready or AppUpdateStates.Restarting || !await _gate.WaitAsync(0, ct))
        {
            return _status;
        }
        try
        {
            if (!settings.Current.AppUpdates)
            {
                return Set(_status with { State = AppUpdateStates.Off, Error = null });
            }
            Set(_status with { State = AppUpdateStates.Checking, Error = null });
            var version = await client.DownloadNewestAsync(ct);
            if (version is null)
            {
                return Set(_status with { State = AppUpdateStates.Idle, Available = null, CheckedAt = DateTimeOffset.Now });
            }
            notifier.NotifyAppUpdateReady(version);
            return Set(_status with { State = AppUpdateStates.Ready, Available = version, CheckedAt = DateTimeOffset.Now });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Checking for a new Update Center version failed");
            return Set(_status with { State = AppUpdateStates.Failed, CheckedAt = DateTimeOffset.Now, Error = ex.Message });
        }
        finally
        {
            if (_status.State == AppUpdateStates.Checking)
            {
                Set(_status with { State = AppUpdateStates.Idle });
            }
            _gate.Release();
        }
    }

    public string? Apply(bool jobsRunning, TimeSpan delay = default)
    {
        if (_status.State == AppUpdateStates.Restarting)
        {
            return "Update Center is already restarting.";
        }
        if (_status.State != AppUpdateStates.Ready)
        {
            return "No downloaded update is waiting.";
        }
        if (jobsRunning)
        {
            return "Wait for the running jobs to finish, then restart to update.";
        }
        if (Interlocked.Exchange(ref _applying, 1) == 1)
        {
            return "Update Center is already restarting.";
        }
        Set(_status with { State = AppUpdateStates.Restarting });
        if (delay <= TimeSpan.Zero)
        {
            client.ApplyAndRestart();
        }
        else
        {
            // Applying exits the process, so a request that asked for it gets its answer first.
            _ = Task.Delay(delay).ContinueWith(_ => client.ApplyAndRestart(), TaskScheduler.Default);
        }
        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!client.IsInstalled)
        {
            return;
        }
        await Task.Delay(StartupDelay, stoppingToken);
        await CheckAsync(stoppingToken);

        var hours = options.Value.IntervalHours;
        if (hours == 0)
        {
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromHours(hours));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await CheckAsync(stoppingToken);
        }
    }

    private AppUpdateStatus Set(AppUpdateStatus next)
    {
        _status = next;
        Changed?.Invoke(next);
        return next;
    }
}
