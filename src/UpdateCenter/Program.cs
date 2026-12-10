using System.Diagnostics;
using UpdateCenter;
using UpdateCenter.Jobs;
using UpdateCenter.Sources;

const string Url = Browser.Url;
const string GuardHeader = "X-UpdateCenter";

Velopack.VelopackApp.Build()
    .SetAutoApplyOnStartup(new SettingsStore().Current.AppUpdates)
    .OnAfterInstallFastCallback(_ => Autostart.Apply(new SettingsStore().Current.StartWithWindows))
    .OnAfterUpdateFastCallback(_ => Autostart.Apply(new SettingsStore().Current.StartWithWindows))
    .OnBeforeUninstallFastCallback(_ => Autostart.Remove())
    .Run();

using var instance = SingleInstance.Acquire();
if (instance is null)
{
    SingleInstance.AskRunningToShow();
    return;
}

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
builder.Services.AddSingleton<IPackageSource, RustupSource>();
builder.Services.AddSingleton<IPackageSource, CargoSource>();
builder.Services.AddSingleton<IPackageSource, PnpmSource>();
builder.Services.AddSingleton<IPackageSource, PowerShellModuleSource>();
builder.Services.AddSingleton(sp => new PackageCatalog(
    sp.GetServices<IPackageSource>(), sp.GetRequiredService<ILogger<PackageCatalog>>(), PackageCatalog.DefaultCachePath));
builder.Services.AddSingleton<PackageInsights>();
builder.Services.AddSingleton<HistoryStore>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<AutoUpdater>();
builder.Services.AddSingleton<PathWriter>();
builder.Services.AddSingleton<ToolScanner>();
builder.Services.AddSingleton(new AppWindow(args.Contains("--browser")));
builder.Services.AddSingleton<IAppUpdateClient, VelopackUpdateClient>();
builder.Services.AddSingleton<AppUpdater>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AppUpdater>());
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

app.MapGet("/api/path-health", (PathWriter writer) =>
{
    var entries = PathReader.ReadAll();
    var extensions = ToolScanner.PathExtensions();
    var issues = PathHealth.Analyze(entries, folder =>
    {
        try
        {
            return Directory.EnumerateFiles(folder).Where(f => extensions.Contains(Path.GetExtension(f))).Select(Path.GetFileNameWithoutExtension).OfType<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    });
    return new
    {
        user = PathReader.ReadRaw(PathReader.User).Raw,
        machine = PathReader.ReadRaw(PathReader.Machine).Raw,
        entries,
        issues,
        backups = writer.List(),
    };
});

app.MapGet("/api/path-backups", (PathWriter writer) => writer.List());

app.MapPost("/api/path-fix", (PathFixRequest request, PathWriter writer, UpdateJobQueue queue) =>
{
    if (!PathReader.IsScope(request.Scope))
    {
        return Results.BadRequest(new { error = "Scope must be User or Machine." });
    }
    var current = PathReader.ReadRaw(request.Scope);
    if (request.Raw != current.Raw)
    {
        return Results.Conflict(new { error = $"The {request.Scope} PATH changed since the page loaded it. Refresh and try again." });
    }
    if (PathHealth.Remove(current, request.RemoveIndexes ?? []) is not { } next)
    {
        return Results.BadRequest(new { error = "Choose entries that exist in the PATH." });
    }
    var backup = writer.Backup(current);
    var count = request.RemoveIndexes!.Count;
    var command = PathWriter.WriteCommand(request.Scope, next, current.Expandable,
        $"remove {count} {request.Scope} PATH entr{(count == 1 ? "y" : "ies")} (backup {backup})");
    var job = queue.Enqueue(new JobRequest("path-fix", "path", $"Clean up the {request.Scope} PATH", [command], request.Scope));
    return Results.Ok(new { jobId = job.Id, backup });
});

app.MapPost("/api/path-restore", (PathRestoreRequest request, PathWriter writer, UpdateJobQueue queue) =>
{
    if (!PathReader.IsScope(request.Scope) || writer.ReadBackup(request.Backup) is not { } raw)
    {
        return Results.BadRequest(new { error = "Unknown backup." });
    }
    var current = PathReader.ReadRaw(request.Scope);
    var backup = writer.Backup(current);
    var command = PathWriter.WriteCommand(request.Scope, raw, current.Expandable, $"restore the {request.Scope} PATH from {request.Backup} (current value saved as {backup})");
    var job = queue.Enqueue(new JobRequest("path-restore", "path", $"Restore the {request.Scope} PATH", [command], request.Scope));
    return Results.Ok(new { jobId = job.Id, backup });
});

app.MapGet("/api/tools", (ToolScanner scanner) =>
    scanner.Scan().Select(t => new
    {
        tool = t,
        lookedUp = scanner.IsLookedUp(t.Name),
        match = scanner.CachedLookup(t.Name),
    }));

app.MapGet("/api/tools/lookup", async (string name, ToolScanner scanner) =>
    string.IsNullOrWhiteSpace(name) || name.Length > 100
        ? Results.BadRequest(new { error = "Give a tool name." })
        : Results.Ok(new { match = await scanner.LookupAsync(name) }));

app.MapGet("/api/search", async (string source, string q, PackageCatalog catalog, ILogger<PackageCatalog> logger, CancellationToken ct) =>
{
    if (catalog.FindSource(source) is not ISearchableSource searchable)
    {
        return Results.BadRequest(new { error = $"{source} can't be searched." });
    }
    var query = q?.Trim() ?? "";
    if (query.Length is < 2 or > 100 || query.StartsWith('-'))
    {
        return Results.BadRequest(new { error = "Search for 2 to 100 characters." });
    }
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
    timeout.CancelAfter(TimeSpan.FromSeconds(15));
    try
    {
        var hits = await searchable.SearchAsync(query, timeout.Token);
        return Results.Ok(hits.Where(h => PackageIds.IsValid(h.Source, h.Id)).Take(40));
    }
    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
    {
        logger.LogWarning(ex, "Searching {Source} for {Query} failed", source, query);
        return Results.BadRequest(new { error = ex is OperationCanceledException ? $"{source} took too long to answer." : $"{source} search failed: {ex.Message}" });
    }
});

// The first POST that names a package not in the current list: the per-source id check stands in for that guarantee.
app.MapPost("/api/install", (InstallRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    if (catalog.FindSource(request.Source) is not { } source)
    {
        return Results.BadRequest(new { error = $"Packages can't be installed from {request.Source}." });
    }
    if (!PackageIds.IsValid(source.Name, request.Id) || (request.Version is not null && !PackageIds.IsValidVersion(request.Version)))
    {
        return Results.BadRequest(new { error = $"Not a valid {source.Name} package id or version." });
    }
    if (catalog.FindPackage(source.Name, request.Id) is { } installed)
    {
        return Results.BadRequest(new { error = $"{installed.Name} is already installed." });
    }
    var job = queue.Enqueue(new JobRequest("install", source.Name, $"Install {request.Id}", [source.InstallCommand(request.Id, request.Version)],
        request.Id, null, request.Version));
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/tools/recycle", (RecycleRequest request, ToolScanner scanner, HistoryStore history) =>
{
    var tool = scanner.Scan().FirstOrDefault(t => string.Equals(t.Path, request.Path, StringComparison.OrdinalIgnoreCase));
    if (tool is null || tool.Kind != ToolKinds.Unmanaged)
    {
        return Results.BadRequest(new { error = "Only an unmanaged tool from the current list can be moved to the Recycle Bin." });
    }
    if (scanner.RecycleRefusal(tool.Path) is { } refusal)
    {
        return Results.BadRequest(new { error = refusal });
    }
    try
    {
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(tool.Path,
            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
    {
        return Results.BadRequest(new { error = $"Could not move {tool.Name}: {ex.Message}" });
    }
    history.Add(new HistoryEntry(DateTimeOffset.Now, "recycle", "tools", tool.Name, $"Move {tool.Name} to the Recycle Bin",
        tool.ProductVersion, null, true, 0, [$"moved {tool.Path} to the Recycle Bin"]));
    return Results.Ok();
});

app.MapPost("/api/auto-update", (AutoUpdateRequest request, PackageCatalog catalog, SettingsStore settings) =>
{
    var (source, package) = Lookup(catalog, request.Source, request.Id);
    if (source is null || package is null)
    {
        return UnknownPackage(request.Source, request.Id);
    }
    if (request.Enabled && AutoUpdater.Refusal(source.Name, package) is { } refusal)
    {
        return Results.BadRequest(new { error = refusal });
    }
    var key = AutoUpdater.Key(package);
    var next = settings.Update(s => s with
    {
        AutoUpdate = request.Enabled
            ? s.AutoUpdate.Append(key).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : s.AutoUpdate.Where(k => !string.Equals(k, key, StringComparison.OrdinalIgnoreCase)).ToList(),
    });
    return Results.Ok(next);
});

app.MapGet("/api/export", (PackageCatalog catalog, SettingsStore settings) =>
{
    var now = DateTimeOffset.Now;
    var file = ImportPlanner.Export(catalog.Snapshot(), settings.Current, now);
    return Results.File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(file, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }),
        "application/json", $"update-center-packages-{now:yyyy-MM-dd}.json");
});

app.MapPost("/api/import/preview", (ExportFile file, PackageCatalog catalog) =>
{
    if (file.Format != ImportPlanner.Format)
    {
        return Results.BadRequest(new { error = $"This is not an Update Center package list (format {file.Format ?? "missing"})." });
    }
    if (file.Packages is null || file.Packages.Count > ImportPlanner.MaxPackages)
    {
        return Results.BadRequest(new { error = $"A package list holds at most {ImportPlanner.MaxPackages} packages." });
    }
    return Results.Ok(ImportPlanner.Classify(file.Packages, catalog.Snapshot()));
});

app.MapPost("/api/import", (ImportRequest request, PackageCatalog catalog, UpdateJobQueue queue, SettingsStore settings) =>
{
    if (request.Items is not { Count: > 0 and <= ImportPlanner.MaxPackages })
    {
        return Results.BadRequest(new { error = "Choose between 1 and 2000 packages." });
    }
    var plan = ImportPlanner.Plan(request.Items, catalog.Snapshot(), catalog.FindSource, request.ExactVersions, request.RestorePins);
    if (request.RestoreAutoUpdate)
    {
        var keys = request.Items.Where(i => i.AutoUpdate && PackageIds.IsValid(i.Source, i.Id))
            .Select(i => $"{i.Source}/{i.Id}").ToList();
        if (keys.Count > 0)
        {
            settings.Update(s => s with { AutoUpdate = s.AutoUpdate.Concat(keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList() });
        }
    }
    var jobs = plan
        .Select(j => queue.Enqueue(new JobRequest("import", j.Source, $"Import {j.Ids.Count} {j.Source} package{(j.Ids.Count == 1 ? "" : "s")}", j.Commands)))
        .Select(j => new { id = j.Id, source = j.Source })
        .ToList();
    return Results.Ok(new { jobs });
});

app.MapPost("/api/open-folder", (PackageRequest request, PackageCatalog catalog) =>
{
    var (_, package) = Lookup(catalog, request.Source, request.Id);
    if (package?.Location is not { } location || !Directory.Exists(location))
    {
        return Results.BadRequest(new { error = "This package has no known folder." });
    }
    // A trailing backslash before the closing quote ("C:\Program Files\7-Zip\") is misread by
    // explorer.exe, which then opens Documents instead. TrimEndingDirectorySeparator keeps "C:\".
    var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location));
    Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder }, UseShellExecute = false })?.Dispose();
    return Results.Ok();
});

app.MapGet("/api/history", (HistoryStore history) => history.All());

app.MapGet("/api/settings", (SettingsStore settings) => settings.Current);

app.MapGet("/api/about", (SettingsStore settings, HistoryStore history, AppUpdater appUpdater, Microsoft.Extensions.Options.IOptions<BackgroundCheckOptions> check) => new
{
    settingsPath = settings.FilePath,
    historyPath = history.FilePath,
    backgroundCheckHours = check.Value.IntervalHours,
    version = ReleaseNotes.AppVersion,
    appUpdate = appUpdater.Status,
});

app.MapGet("/api/release-notes", (SettingsStore settings) =>
{
    var lastSeen = settings.Current.LastSeenVersion;
    return new
    {
        version = ReleaseNotes.AppVersion,
        lastSeen,
        releases = ReleaseNotes.All,
        unseen = lastSeen == ReleaseNotes.AppVersion ? [] : ReleaseNotes.NewerThan(ReleaseNotes.All, lastSeen, ReleaseNotes.AppVersion),
    };
});

app.MapPost("/api/release-notes/seen", (SettingsStore settings) =>
{
    settings.Update(s => s with { LastSeenVersion = ReleaseNotes.AppVersion });
    return Results.Ok();
});

app.MapPost("/api/settings", (SettingsPatch patch, SettingsStore settings, AppUpdater appUpdater) =>
{
    if (SettingsStore.Validate(patch) is { } error)
    {
        return Results.BadRequest(new { error });
    }
    if (patch.StartWithWindows is { } start && appUpdater.Status.State != AppUpdateStates.Unavailable)
    {
        try
        {
            Autostart.Apply(start);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return Results.BadRequest(new { error = $"Could not change Start with Windows: {ex.Message}" });
        }
    }
    var next = settings.Apply(patch);
    if (patch.AppUpdates is not null)
    {
        _ = appUpdater.CheckAsync(CancellationToken.None);
    }
    return Results.Ok(next);
});

app.MapGet("/api/app-update", (AppUpdater appUpdater) => appUpdater.Status);

app.MapPost("/api/app-update/check", (AppUpdater appUpdater, IHostApplicationLifetime lifetime) => appUpdater.CheckAsync(lifetime.ApplicationStopping));

app.MapPost("/api/app-update/apply", (AppUpdater appUpdater, UpdateJobQueue queue) =>
    appUpdater.Apply(queue.IsBusy, TimeSpan.FromMilliseconds(500)) is { } refusal
        ? Results.BadRequest(new { error = refusal })
        : Results.Ok());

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
            var done = System.Text.Json.JsonSerializer.Serialize(new { state = job.State, exitCode = job.ExitCode, hint = job.Hint });
            await context.Response.WriteAsync($"event: done\ndata: {done}\n\n", ct);
            break;
        }
        await context.Response.Body.FlushAsync(ct);
        await Task.Delay(300, ct);
    }
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    var window = app.Services.GetRequiredService<AppWindow>();
    Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.OnActivated += _ => window.Open();
    instance.OnShowRequested(window.Open);
    if (!args.Contains("--no-browser"))
    {
        window.Open();
    }
});

try
{
    app.Run();
}
catch (IOException ex) when (ex.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
{
    // A WinExe has no console, so without this a taken port ends the app with no trace.
    System.Windows.Forms.MessageBox.Show(
        $"Update Center could not start because {Url} is already in use. An Update Center older than 2.0.0 may still be running: quit it from its tray icon, then start Update Center again.",
        "Update Center", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
}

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

public sealed record ImportRequest(IReadOnlyList<ImportChoice>? Items, bool ExactVersions, bool RestorePins, bool RestoreAutoUpdate);

public sealed record AutoUpdateRequest(string Source, string Id, bool Enabled);

public sealed record PathFixRequest(string Scope, string Raw, IReadOnlyList<int>? RemoveIndexes);

public sealed record PathRestoreRequest(string Scope, string Backup);

public sealed record InstallRequest(string Source, string Id, string? Version);

public sealed record RecycleRequest(string Path);
