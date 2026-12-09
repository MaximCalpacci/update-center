using Microsoft.Extensions.Options;
using UpdateCenter.Jobs;

namespace UpdateCenter;

public sealed class BackgroundCheckOptions
{
    public double IntervalHours { get; set; } = 4;
}

public sealed class BackgroundCheckOptionsValidator : IValidateOptions<BackgroundCheckOptions>
{
    public const double MinHours = 0.25;
    public const double MaxHours = 720;

    public ValidateOptionsResult Validate(string? name, BackgroundCheckOptions options) =>
        options.IntervalHours == 0 || options.IntervalHours is >= MinHours and <= MaxHours
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"BackgroundCheck:IntervalHours must be 0 (off) or between {MinHours} and {MaxHours} hours, not {options.IntervalHours}.");
}

public sealed class BackgroundCheck(
    PackageCatalog catalog,
    PackageInsights insights,
    UpdateJobQueue jobs,
    Notifier notifier,
    AutoUpdater autoUpdater,
    IOptions<BackgroundCheckOptions> options,
    ILogger<BackgroundCheck> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // A list loaded from the disk cache is shown at once, then replaced by a fresh one here.
            await catalog.GetAsync(catalog.FromCache, stoppingToken);
            insights.WarmUp();
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "First package load failed");
        }

        var hours = options.Value.IntervalHours;
        if (hours == 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(hours));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (jobs.IsBusy)
            {
                continue;
            }
            logger.LogInformation("Background check for updates");
            try
            {
                var results = await catalog.GetAsync(true, stoppingToken);
                insights.WarmUp();
                var automatic = autoUpdater.Run().Select(AutoUpdater.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                notifier.NotifyUpdates(results.SelectMany(r => r.Packages)
                    .Where(p => p.UpdateAvailable && !p.Pinned && !automatic.Contains(AutoUpdater.Key(p)))
                    .ToList());
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Background check failed");
            }
        }
    }
}
