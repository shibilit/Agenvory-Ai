using Agenvory.Infrastructure.Queue;
using Microsoft.Extensions.Options;

namespace Agenvory.Worker;

/// <summary>
/// Pulls runs off the queue and executes them, one at a time.
/// </summary>
/// <remarks>
/// <para>
/// All the decisions live in <see cref="RunProcessor"/>; this only decides when to ask
/// for more work. It processes serially on purpose: a single run already fans out into
/// parallel agent tasks bounded by <c>MaxParallelTasks</c>, so running several at once
/// here would multiply that against the API rate limit. Scale by running more worker
/// instances — the claim is safe across them.
/// </para>
/// </remarks>
public sealed class RunExecutionWorker : BackgroundService
{
    private readonly RunProcessor _processor;
    private readonly WorkerOptions _options;
    private readonly ILogger<RunExecutionWorker> _logger;
    private readonly string _workerId;

    public RunExecutionWorker(
        RunProcessor processor,
        IOptions<WorkerOptions> options,
        ILogger<RunExecutionWorker> logger)
    {
        _processor = processor;
        _options = options.Value;
        _logger = logger;

        // Machine name plus process id, so a claim in the database can be traced back
        // to the instance holding it when several are running.
        _workerId = $"{Environment.MachineName}:{Environment.ProcessId}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Run execution worker {WorkerId} started; polling every {IdleMs}ms when idle.",
            _workerId, _options.IdlePollMilliseconds);

        var idleDelay = TimeSpan.FromMilliseconds(_options.IdlePollMilliseconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await _processor.ProcessNextAsync(_workerId, stoppingToken);

                if (!processed)
                {
                    await Task.Delay(idleDelay, stoppingToken);
                }

                // No delay after a run: if the queue is busy, keep going.
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Claiming failed — the database is down, most likely. Keep the loop
                // alive and wait: a worker that exits on a transient fault stops
                // draining the queue until someone notices.
                _logger.LogError(ex, "The run execution loop failed; retrying shortly.");

                await Delay(idleDelay, stoppingToken);
            }
        }

        _logger.LogInformation("Run execution worker {WorkerId} stopping.", _workerId);
    }

    private static async Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
