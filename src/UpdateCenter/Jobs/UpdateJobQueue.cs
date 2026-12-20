using System.Collections.Concurrent;
using System.Threading.Channels;

namespace UpdateCenter.Jobs;

public sealed record JobRequest(
    string Action,
    string Source,
    string Title,
    IReadOnlyList<CommandSpec> Commands,
    string? PackageId = null,
    string? FromVersion = null,
    string? ToVersion = null);

public sealed class UpdateJob(string id, JobRequest request)
{
    private readonly List<string> _lines = [];
    private readonly Lock _gate = new();

    public string Id { get; } = id;
    public JobRequest Request { get; } = request;
    public string Action => Request.Action;
    public string Source => Request.Source;
    public string Title => Request.Title;
    public string? PackageId => Request.PackageId;
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;
    public string State { get; private set; } = "queued";
    public int? ExitCode { get; private set; }
    public string? Hint { get; private set; }

    public void Append(string line)
    {
        lock (_gate)
        {
            _lines.Add(line);
        }
    }

    public (IReadOnlyList<string> Lines, bool Finished) Snapshot(int from)
    {
        lock (_gate)
        {
            return (_lines.Skip(from).ToList(), State is "succeeded" or "failed");
        }
    }

    public void MarkRunning() => State = "running";

    public void Finish(int exitCode, string? hint = null)
    {
        lock (_gate)
        {
            ExitCode = exitCode;
            Hint = hint;
            State = exitCode == 0 ? "succeeded" : "failed";
        }
    }
}

public sealed class UpdateJobQueue(PackageCatalog catalog, HistoryStore history, ILogger<UpdateJobQueue> logger) : BackgroundService
{
    private readonly Channel<UpdateJob> _queue = Channel.CreateUnbounded<UpdateJob>();
    private readonly ConcurrentDictionary<string, UpdateJob> _jobs = new();

    public event Action<UpdateJob, int, bool>? JobFinished;

    public UpdateJob Enqueue(JobRequest request)
    {
        var job = new UpdateJob(Guid.NewGuid().ToString("N"), request);
        _jobs[job.Id] = job;
        _queue.Writer.TryWrite(job);
        return job;
    }

    public UpdateJob? Find(string id) => _jobs.GetValueOrDefault(id);

    public IEnumerable<UpdateJob> All => _jobs.Values.OrderBy(j => j.CreatedAt);

    public bool IsBusy => _jobs.Values.Any(j => j.State is "queued" or "running");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            job.MarkRunning();
            var exitCode = 0;
            var source = catalog.FindSource(job.Source);
            try
            {
                foreach (var command in job.Request.Commands)
                {
                    job.Append($"> {command}");
                    var code = await ProcessRunner.StreamAsync(command, job.Append, stoppingToken);
                    job.Append($"exit code {code}");
                    if (code != 0 && !command.Elevated && source?.NeedsAdministrator(code) == true)
                    {
                        job.Append("This needs administrator rights, so it runs again as administrator.");
                        code = await ProcessRunner.StreamAsync(command with { Elevated = true }, job.Append, stoppingToken);
                    }
                    exitCode = exitCode == 0 ? code : exitCode;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Job {Title} failed", job.Title);
                job.Append($"error: {ex.Message}");
                exitCode = -1;
            }
            var hint = exitCode == 0 ? null : source?.ExplainFailure(exitCode);
            if (hint is not null)
            {
                job.Append(hint);
            }

            job.Append("refreshing package list...");
            try
            {
                await catalog.RefreshAsync(job.Source, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Refresh after {Title} failed", job.Title);
                job.Append($"could not refresh the list: {ex.Message}");
            }
            var restartPending = RestartPendingAfter(job);
            if (restartPending > 0)
            {
                job.Append($"Some files are replaced at the next restart ({restartPending}).");
            }
            Record(job, exitCode, restartPending > 0);
            job.Finish(exitCode, hint);
            try
            {
                JobFinished?.Invoke(job, exitCode, restartPending > 0);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Handling the end of {Title} failed", job.Title);
            }
        }
    }

    private int RestartPendingAfter(UpdateJob job)
    {
        var package = job.Request.PackageId is null ? null : catalog.FindPackage(job.Request.Source, job.Request.PackageId);
        return package?.RestartPending == true ? PendingRenames.For(PendingRenames.Read(), package.Location).Count : 0;
    }

    private void Record(UpdateJob job, int exitCode, bool restartPending)
    {
        try
        {
            var (lines, _) = job.Snapshot(0);
            var request = job.Request;
            var after = request.PackageId is null ? null : catalog.FindPackage(request.Source, request.PackageId);
            var toVersion = request.Action == "update" ? after?.Installed ?? request.ToVersion : request.ToVersion;
            history.Add(new HistoryEntry(DateTimeOffset.Now, request.Action, request.Source, request.PackageId, request.Title,
                request.FromVersion, toVersion, exitCode == 0, exitCode, lines, restartPending));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not save history for {Title}", job.Title);
        }
    }
}
