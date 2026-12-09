using System.Collections.Concurrent;
using UpdateCenter.Jobs;

namespace UpdateCenter;

public sealed record AutoUpdatePlan(IReadOnlyList<PackageInfo> Update, IReadOnlyList<PackageInfo> SkippedRunning);

public sealed class AutoUpdater
{
    private readonly PackageCatalog _catalog;
    private readonly UpdateJobQueue _jobs;
    private readonly SettingsStore _settings;
    private readonly Notifier _notifier;
    private readonly ILogger<AutoUpdater> _logger;
    private readonly ConcurrentDictionary<string, PackageInfo> _batch = new();
    private readonly ConcurrentBag<(string Name, string? From, string? To)> _updated = [];
    private readonly ConcurrentBag<string> _failed = [];

    public AutoUpdater(PackageCatalog catalog, UpdateJobQueue jobs, SettingsStore settings, Notifier notifier, ILogger<AutoUpdater> logger)
    {
        _catalog = catalog;
        _jobs = jobs;
        _settings = settings;
        _notifier = notifier;
        _logger = logger;
        jobs.JobFinished += OnJobFinished;
    }

    public static string Key(PackageInfo package) => $"{package.Source}/{package.Id}";

    public static string? Refusal(string source, PackageInfo package) =>
        source == "drivers" ? "Drivers are installed one at a time with administrator rights, so they can't update automatically."
        : package.Pinned ? "Pinned packages stay on their version; unpin it first."
        : PackageInsights.ProtectedReason(source, package) is { } reason ? $"Update Center depends on it. {reason}"
        : null;

    public static AutoUpdatePlan Plan(IReadOnlyList<PackageInfo> packages, IReadOnlyCollection<string> allowlist, Func<PackageInfo, bool> isRunning)
    {
        var allowed = allowlist.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var update = new List<PackageInfo>();
        var running = new List<PackageInfo>();
        foreach (var package in packages.Where(p => p.UpdateAvailable && allowed.Contains(Key(p)) && Refusal(p.Source, p) is null))
        {
            (isRunning(package) ? running : update).Add(package);
        }
        return new AutoUpdatePlan(update, running);
    }

    // Returns the packages queued, so the caller can leave them out of the "updates available" toast.
    public IReadOnlyList<PackageInfo> Run()
    {
        if (_jobs.IsBusy || !_batch.IsEmpty)
        {
            return [];
        }
        var packages = _catalog.Snapshot().SelectMany(r => r.Packages).ToList();
        var plan = Plan(packages, _settings.Current.AutoUpdate, p => PackageInsights.RunningFrom(p.Location).Count > 0);
        foreach (var skipped in plan.SkippedRunning)
        {
            _logger.LogInformation("Auto-update of {Package} skipped: it is running", skipped.Name);
        }

        foreach (var package in plan.Update)
        {
            if (_catalog.FindSource(package.Source) is not { } source)
            {
                continue;
            }
            var job = _jobs.Enqueue(new JobRequest("auto-update", source.Name, $"Update {package.Name} automatically",
                [source.UpdateCommand(package)], package.Id, package.Installed, package.Latest));
            _batch[job.Id] = package;
        }
        return plan.Update;
    }

    private void OnJobFinished(UpdateJob job, int exitCode, bool restartPending)
    {
        if (!_batch.TryRemove(job.Id, out var package))
        {
            return;
        }
        var after = _catalog.FindPackage(package.Source, package.Id);
        if (exitCode == 0)
        {
            _updated.Add((package.Name, package.Installed, after?.Installed ?? package.Latest));
        }
        else
        {
            _failed.Add(package.Name);
        }
        if (restartPending)
        {
            _notifier.NotifyRestartNeeded(after ?? package);
        }

        if (_batch.IsEmpty)
        {
            var updated = _updated.ToList();
            var failed = _failed.ToList();
            _updated.Clear();
            _failed.Clear();
            _notifier.NotifyJobsFinished(updated, failed);
        }
    }
}
