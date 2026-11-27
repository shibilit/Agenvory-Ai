using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure.Queue;
using Microsoft.Extensions.Options;

namespace Agenvory.Worker;

/// <summary>
/// Returns runs whose worker went away to the queue.
/// </summary>
/// <remarks>
/// This is what makes the queue durable in practice rather than only on paper. A run is
/// claimed by setting a timestamp, not by holding a lock, so a worker that is killed
/// mid-run leaves a row marked Running that nothing will ever finish. Without this it
/// would sit there forever; with it, the run is picked up again once the lease expires.
/// Every worker instance runs one, and the recovery statements are safe to run
/// concurrently.
/// </remarks>
public sealed class AbandonedRunReaper : BackgroundService
{
    private readonly IRunDispatcher _dispatcher;
    private readonly WorkerOptions _options;
    private readonly ILogger<AbandonedRunReaper> _logger;

    public AbandonedRunReaper(
        IRunDispatcher dispatcher,
        IOptions<WorkerOptions> options,
        ILogger<AbandonedRunReaper> logger)
    {
        _dispatcher = dispatcher;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(_options.RecoveryIntervalSeconds);

        _logger.LogInformation(
            "Abandoned-run reaper started; checking every {IntervalSeconds}s for claims " +
            "older than {LeaseSeconds}s.",
            _options.RecoveryIntervalSeconds, _options.LeaseSeconds);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _dispatcher.RecoverAbandonedAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Recovery is a background sweep; a failed pass is logged and retried
                // on the next tick rather than taking the host down.
                _logger.LogError(ex, "The abandoned-run sweep failed; will retry.");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("Abandoned-run reaper stopping.");
    }
}
