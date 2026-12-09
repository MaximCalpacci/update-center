using System.Diagnostics;
using UpdateCenter;
using UpdateCenter.Jobs;
using UpdateCenter.Sources;

const string Url = Browser.Url;
const string GuardHeader = "X-UpdateCenter";

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Url);

builder.Services.AddHttpClient("registry", c =>
{
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("UpdateCenter/1.0");
});
builder.Services.AddSingleton(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient("registry"));
builder.Services.AddSingleton<IPackageSource>(_ => new WingetSource("winget"));
builder.Services.AddSingleton<IPackageSource>(_ => new WingetSource("msstore"));
builder.Services.AddSingleton<IPackageSource, NpmSource>();
builder.Services.AddSingleton<IPackageSource, PipxSource>();
builder.Services.AddSingleton<IPackageSource, UvToolSource>();
builder.Services.AddSingleton<IPackageSource, DotnetToolSource>();
builder.Services.AddSingleton<IPackageSource, PnpmSource>();
builder.Services.AddSingleton<IPackageSource, PowerShellModuleSource>();
builder.Services.AddSingleton<IPackageSource, DriverSource>();
builder.Services.AddSingleton<PackageCatalog>();
builder.Services.AddSingleton<PackageInsights>();
builder.Services.AddSingleton<HistoryStore>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<Notifier>();
if (!args.Contains("--no-tray"))
{
    builder.Services.AddHostedService<TrayIcon>();
}
builder.Services.AddSingleton<UpdateJobQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateJobQueue>());
builder.Services.AddOptions<BackgroundCheckOptions>()
    .Bind(builder.Configuration.GetSection("BackgroundCheck"))
    .ValidateOnStart();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<BackgroundCheckOptions>, BackgroundCheckOptionsValidator>();
builder.Services.AddHostedService<BackgroundCheck>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Without this the browser keeps old scripts after a republish while index.html is already new.
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});

app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) && context.Request.Headers[GuardHeader] != "1")
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.MapGet("/api/packages", (bool? refresh, PackageCatalog catalog, CancellationToken ct) =>
    catalog.GetAsync(refresh == true, ct));

app.MapGet("/api/status", (PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var results = catalog.Snapshot();
    var loaded = results.Where(r => r.CheckedAt != DateTimeOffset.MinValue).ToList();
    return new
    {
        loaded = catalog.IsLoaded,
        updates = results.Sum(r => r.Packages.Count(p => p.UpdateAvailable && !p.Pinned)),
        checkedAt = loaded.Count == 0 ? (DateTimeOffset?)null : loaded.Min(r => r.CheckedAt),
        busy = queue.IsBusy,
    };
});

app.MapGet("/api/details", async (string source, string id, PackageCatalog catalog, PackageInsights insights, CancellationToken ct) =>
    Lookup(catalog, source, id) is var (s, p) && s is not null && p is not null
        ? Results.Ok(await insights.DetailsAsync(s, p, ct))
        : UnknownPackage(source, id));

app.MapGet("/api/in-use", (string source, string id, PackageCatalog catalog) =>
    Lookup(catalog, source, id) is var (s, p) && s is not null && p is not null
        ? Results.Ok(new { running = PackageInsights.RunningFrom(p.Location), protectedReason = PackageInsights.ProtectedReason(s.Name, p) })
        : UnknownPackage(source, id));

app.MapPost("/api/update", (PackageRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var (source, package) = Lookup(catalog, request.Source, request.Id);
    if (source is null || package is null)
    {
        return UnknownPackage(request.Source, request.Id);
    }
    if (!package.UpdateAvailable && source is DriverSource)
    {
        return Results.BadRequest(new { error = $"Windows Update offers no driver update for {package.Name}." });
    }
    var job = queue.Enqueue(new JobRequest("update", source.Name, $"Update {package.Name}", [source.UpdateCommand(package)],
        package.Id, package.Installed, package.Latest));
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/update-all", (UpdateAllRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var sources = string.IsNullOrEmpty(request.Source)
        ? catalog.Sources
        : catalog.FindSource(request.Source) is { } one ? [one] : [];
    if (sources.Count == 0)
    {
        return Results.BadRequest(new { error = $"Unknown source {request.Source}" });
    }

    var jobs = sources
        .Where(s => catalog.Packages(s.Name).Any(p => p.UpdateAvailable && !p.Pinned))
        .Select(s => (Source: s, Commands: s.UpdateAllCommands(catalog.Packages(s.Name))))
        .Where(s => s.Commands.Count > 0)
        .Select(s => queue.Enqueue(new JobRequest("update-all", s.Source.Name, $"Update all {s.Source.Name} packages", s.Commands)))
        .Select(j => new { id = j.Id, source = j.Source })
        .ToList();
    return Results.Ok(new { jobs });
});

app.MapPost("/api/uninstall", (PackageRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var (source, package) = Lookup(catalog, request.Source, request.Id);
    if (source is null || package is null)
    {
        return UnknownPackage(request.Source, request.Id);
    }
    if (PackageInsights.ProtectedReason(source.Name, package) is { } reason)
    {
        return Results.BadRequest(new { error = $"{package.Name} cannot be deleted here. {reason}" });
    }
    var job = queue.Enqueue(new JobRequest("uninstall", source.Name, $"Delete {package.Name}", [source.UninstallCommand(package)],
        package.Id, package.Installed));
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/pin", (PinRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var package = catalog.FindPackage("winget", request.Id);
    if (package is null)
    {
        return UnknownPackage("winget", request.Id);
    }
    var title = $"{(request.Pinned ? "Pin" : "Unpin")} {package.Name}";
    var job = queue.Enqueue(new JobRequest(request.Pinned ? "pin" : "unpin", "winget", title,
        [WingetSource.PinCommand(package.Id, request.Pinned)], package.Id, package.Installed));
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/finish-pending", (PackageRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var (source, package) = Lookup(catalog, request.Source, request.Id);
    if (source is null || package is null)
    {
        return UnknownPackage(request.Source, request.Id);
    }
    var pending = PendingRenames.For(PendingRenames.Read(), package.Location);
    if (pending.Count == 0 || package.Location is not { } location)
    {
        return Results.BadRequest(new { error = $"{package.Name} has no files waiting for a restart." });
    }
    if (PackageInsights.RunningFrom(location) is { Count: > 0 } running)
    {
        return Results.BadRequest(new { error = $"Close {string.Join(", ", running.Select(r => r.Name).Distinct())} first." });
    }

    string script;
    try
    {
        script = PendingRenames.FinishScript(pending, location);
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
    var display = $"finish {pending.Count} pending file{(pending.Count == 1 ? "" : "s")} in {location}";
    var command = PendingRenames.NeedsAdmin(location) ? PowerShellScript.Elevated(script, display) : PowerShellScript.Run(script, display);
    var job = queue.Enqueue(new JobRequest("finish-pending", source.Name, $"Finish pending files for {package.Name}", [command],
        package.Id, package.Installed));
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/open-folder", (PackageRequest request, PackageCatalog catalog) =>
{
    var (_, package) = Lookup(catalog, request.Source, request.Id);
    if (package?.Location is not { } location || !Directory.Exists(location))
    {
        return Results.BadRequest(new { error = "This package has no known folder." });
    }
    Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { location }, UseShellExecute = false })?.Dispose();
    return Results.Ok();
});

app.MapGet("/api/history", (HistoryStore history) => history.All());

app.MapGet("/api/settings", (SettingsStore settings) => settings.Current);

app.MapGet("/api/about", (SettingsStore settings, HistoryStore history, Microsoft.Extensions.Options.IOptions<BackgroundCheckOptions> check) => new
{
    settingsPath = settings.FilePath,
    historyPath = history.FilePath,
    backgroundCheckHours = check.Value.IntervalHours,
});

app.MapPost("/api/settings", (SettingsPatch patch, SettingsStore settings) =>
    SettingsStore.Validate(patch) is { } error
        ? Results.BadRequest(new { error })
        : Results.Ok(settings.Apply(patch)));

app.MapGet("/api/jobs", (UpdateJobQueue queue) =>
    queue.All.Select(j => new { j.Id, j.Action, j.Source, j.PackageId, j.Title, j.State, j.ExitCode, j.CreatedAt }));

app.MapGet("/api/jobs/{id}/stream", async (string id, UpdateJobQueue queue, HttpContext context, CancellationToken ct) =>
{
    var job = queue.Find(id);
    if (job is null)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.Headers.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache";
    var sent = 0;
    while (!ct.IsCancellationRequested)
    {
        var (lines, finished) = job.Snapshot(sent);
        foreach (var line in lines)
        {
            await context.Response.WriteAsync($"data: {System.Text.Json.JsonSerializer.Serialize(line)}\n\n", ct);
        }
        sent += lines.Count;
        if (finished)
        {
            await context.Response.WriteAsync($"event: done\ndata: {{\"state\":\"{job.State}\",\"exitCode\":{job.ExitCode}}}\n\n", ct);
            break;
        }
        await context.Response.Body.FlushAsync(ct);
        await Task.Delay(300, ct);
    }
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.OnActivated += _ => Browser.Open();
    if (!args.Contains("--no-browser"))
    {
        Browser.Open();
    }
});

app.Run();

static (IPackageSource? Source, PackageInfo? Package) Lookup(PackageCatalog catalog, string source, string id)
{
    var found = catalog.FindSource(source);
    return (found, found is null ? null : catalog.FindPackage(found.Name, id));
}

static IResult UnknownPackage(string source, string id) =>
    Results.BadRequest(new { error = $"Unknown package {source}/{id}. Refresh the list first." });

public sealed record PackageRequest(string Source, string Id);

public sealed record UpdateAllRequest(string? Source);

public sealed record PinRequest(string Id, bool Pinned);
