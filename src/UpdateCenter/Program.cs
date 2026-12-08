using System.Diagnostics;
using UpdateCenter;
using UpdateCenter.Jobs;
using UpdateCenter.Sources;

const string Url = "http://127.0.0.1:5180";
const string GuardHeader = "X-UpdateCenter";

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Url);

builder.Services.AddHttpClient("registry", c =>
{
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("UpdateCenter/1.0");
});
builder.Services.AddSingleton(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient("registry"));
builder.Services.AddSingleton<IPackageSource, WingetSource>();
builder.Services.AddSingleton<IPackageSource, NpmSource>();
builder.Services.AddSingleton<IPackageSource, PipxSource>();
builder.Services.AddSingleton<IPackageSource, UvToolSource>();
builder.Services.AddSingleton<IPackageSource, DotnetToolSource>();
builder.Services.AddSingleton<PackageCatalog>();
builder.Services.AddSingleton<UpdateJobQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateJobQueue>());

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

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

app.MapPost("/api/update", (UpdateRequest request, PackageCatalog catalog, UpdateJobQueue queue) =>
{
    var source = catalog.FindSource(request.Source);
    var package = source is null ? null : catalog.FindPackage(source.Name, request.Id);
    if (source is null || package is null)
    {
        return Results.BadRequest(new { error = $"Unknown package {request.Source}/{request.Id}. Refresh the list first." });
    }
    var job = queue.Enqueue(source.Name, $"{source.Name}: {package.Name}", [source.UpdateCommand(package)]);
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
        .Where(s => catalog.Packages(s.Name).Any(p => p.UpdateAvailable))
        .Select(s => queue.Enqueue(s.Name, $"{s.Name}: update all", s.UpdateAllCommands(catalog.Packages(s.Name))))
        .Select(j => j.Id)
        .ToList();
    return Results.Ok(new { jobIds = jobs });
});

app.MapGet("/api/jobs", (UpdateJobQueue queue) =>
    queue.All.Select(j => new { j.Id, j.Source, j.Title, j.State, j.ExitCode }));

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
    if (!args.Contains("--no-browser"))
    {
        Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
    }
});

app.Run();

public sealed record UpdateRequest(string Source, string Id);

public sealed record UpdateAllRequest(string? Source);
