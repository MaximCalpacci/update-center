using System.Collections.Concurrent;
using System.Threading.Channels;

namespace UpdateCenter.Jobs;

public sealed class UpdateJob(string id, string source, string title, IReadOnlyList<CommandSpec> commands)
{
    private readonly List<string> _lines = [];
    private readonly Lock _gate = new();

    public string Id { get; } = id;
    public string Source { get; } = source;
    public string Title { get; } = title;
    public IReadOnlyList<CommandSpec> Commands { get; } = commands;
    public string State { get; private set; } = "queued";
    public int? ExitCode { get; private set; }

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

    public void Finish(int exitCode)
    {
        lock (_gate)
        {
            ExitCode = exitCode;
            State = exitCode == 0 ? "succeeded" : "failed";
        }
    }
}

public sealed class UpdateJobQueue(PackageCatalog catalog, ILogger<UpdateJobQueue> logger) : BackgroundService
{
    private readonly Channel<UpdateJob> _queue = Channel.CreateUnbounded<UpdateJob>();
    private readonly ConcurrentDictionary<string, UpdateJob> _jobs = new();

    public UpdateJob Enqueue(string source, string title, IReadOnlyList<CommandSpec> commands)
    {
        var job = new UpdateJob(Guid.NewGuid().ToString("N"), source, title, commands);
        _jobs[job.Id] = job;
        _queue.Writer.TryWrite(job);
        return job;
    }

    public UpdateJob? Find(string id) => _jobs.GetValueOrDefault(id);

    public IEnumerable<UpdateJob> All => _jobs.Values;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            job.MarkRunning();
            var exitCode = 0;
            try
            {
                foreach (var command in job.Commands)
                {
                    job.Append($"> {command}");
                    var code = await ProcessRunner.StreamAsync(command, job.Append, stoppingToken);
                    job.Append($"exit code {code}");
                    exitCode = exitCode == 0 ? code : exitCode;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Update job {Title} failed", job.Title);
                job.Append($"error: {ex.Message}");
                exitCode = -1;
            }

            job.Append("refreshing package list...");
            await catalog.RefreshAsync(job.Source, stoppingToken);
            job.Finish(exitCode);
        }
    }
}
