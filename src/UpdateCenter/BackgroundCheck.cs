using Microsoft.Extensions.Options;
using UpdateCenter.Jobs;

namespace UpdateCenter;

public sealed class BackgroundCheckOptions
{
    public double IntervalHours { get; set; } = 4;
}

public sealed class BackgroundCheckOptionsValidator : IValidateOptions<BackgroundCheckOptions>
{
    public const double MinHours = 0.01;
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
    IOptions<BackgroundCheckOptions> options,
    ILogger<BackgroundCheck> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await catalog.GetAsync(false, stoppingToken);
        insights.WarmUp();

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
            await catalog.GetAsync(true, stoppingToken);
            insights.WarmUp();
        }
    }
}
