using Agenvory.Application.Interfaces;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.AI.Claude;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.Queue;

/// <summary>
/// Claims one run and executes it. This is the whole of the worker's job; the hosted
/// service around it only decides when to call it.
/// </summary>
/// <remarks>
/// Kept separate from the <c>BackgroundService</c> so a run can be driven directly —
/// the tests process a run without hosting anything, and without waiting on a poll
/// interval.
/// </remarks>
public sealed class RunProcessor
{
    private readonly IRunDispatcher _dispatcher;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WorkerOptions _options;
    private readonly ILogger<RunProcessor> _logger;

    public RunProcessor(
        IRunDispatcher dispatcher,
        IServiceScopeFactory scopeFactory,
        IOptions<WorkerOptions> options,
        ILogger<RunProcessor> logger)
    {
        _dispatcher = dispatcher;
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Claims and executes one run.
    /// </summary>
    /// <returns>False when the queue was empty, so the caller knows to wait.</returns>
    public async Task<bool> ProcessNextAsync(string workerId, CancellationToken cancellationToken)
    {
        var claimed = await _dispatcher.ClaimNextAsync(workerId, cancellationToken);

        if (claimed is null)
        {
            return false;
        }

        await ExecuteAsync(claimed, cancellationToken);

        return true;
    }

    private async Task ExecuteAsync(ClaimedRun claimed, CancellationToken cancellationToken)
    {
        // One scope per run. The tenant is set first, before anything resolves a
        // database context, because the context captures the organization id when it is
        // constructed.
        await using var scope = _scopeFactory.CreateAsyncScope();

        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        if (tenant is WorkerTenantContext worker)
        {
            worker.SetOrganization(claimed.OrganizationId);
        }
        else
        {
            // The worker host must register the settable context. Failing loudly beats
            // executing the run against whatever tenant happened to be configured.
            throw new InvalidOperationException(
                $"Expected {nameof(WorkerTenantContext)} but found " +
                $"{tenant.GetType().Name}. A worker resolves its tenant per run.");
        }

        var queue = scope.ServiceProvider.GetRequiredService<IRunQueue>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IAgentOrchestrator>();
        var runs = scope.ServiceProvider.GetRequiredService<IRunRepository>();

        // Cancellation is cooperative: a cancel request lands in the database and this
        // poll notices it. Nothing here can reach into the orchestrator and stop it.
        using var cancelWatch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var poller = StartCancellationPoll(queue, claimed.RunId, cancelWatch);

        try
        {
            var result = await orchestrator.RunAsync(
                claimed.UserInput, claimed.RunId, cancelWatch.Token);

            await runs.CompleteAsync(result, EstimateCost(result), CancellationToken.None);

            _logger.LogInformation(
                "Run {RunId} finished as {Status} using {Tokens} tokens.",
                claimed.RunId, result.Status, result.TotalTokens);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The worker itself is shutting down. Put the run back rather than failing
            // it: nothing is wrong with the work, this process is just stopping, and
            // the lease would return it anyway once it expired.
            _logger.LogInformation(
                "Worker is stopping; returning run {RunId} to the queue.", claimed.RunId);

            await queue.SettleAsync(
                claimed.RunId, RunStatus.Queued,
                "Returned to the queue when the worker shut down.", CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Run {RunId} was cancelled on request.", claimed.RunId);

            await queue.SettleAsync(
                claimed.RunId, RunStatus.Cancelled,
                "Cancelled while running, at the caller's request.", CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The orchestrator returns failures rather than throwing, so reaching here
            // means something unforeseen. The run is settled either way: leaving it
            // Running would make the lease reclaim it and repeat the same crash.
            _logger.LogError(ex, "Run {RunId} threw while executing.", claimed.RunId);

            var lastAttempt = claimed.Attempt >= _options.MaxAttempts;

            await queue.SettleAsync(
                claimed.RunId,
                lastAttempt ? RunStatus.Failed : RunStatus.Queued,
                lastAttempt
                    ? $"Failed after {claimed.Attempt} attempt(s): {ex.Message}"
                    : $"Attempt {claimed.Attempt} threw and will be retried: {ex.Message}",
                CancellationToken.None);
        }
    }

    /// <summary>
    /// Polls for a cancellation request and trips the token when one arrives.
    /// </summary>
    private Timer StartCancellationPoll(
        IRunQueue queue,
        Guid runId,
        CancellationTokenSource cancelWatch)
    {
        var interval = TimeSpan.FromSeconds(_options.CancellationPollSeconds);

        return new Timer(
            async _ =>
            {
                try
                {
                    if (await queue.IsCancellationRequestedAsync(runId, CancellationToken.None)
                        && !cancelWatch.IsCancellationRequested)
                    {
                        _logger.LogInformation(
                            "Cancellation requested for run {RunId}; stopping it.", runId);

                        await cancelWatch.CancelAsync();
                    }
                }
                catch (Exception ex)
                {
                    // A failed poll must not bring down the run it is watching.
                    _logger.LogWarning(
                        ex, "Could not check for a cancellation request on run {RunId}.", runId);
                }
            },
            state: null,
            dueTime: interval,
            period: interval);
    }

    /// <summary>
    /// Sums per-execution cost. A run can span models, so it is priced execution by
    /// execution; the total is null if any model cannot be priced, because a partial sum
    /// presented as the run's cost would understate the bill.
    /// </summary>
    private static decimal? EstimateCost(Application.Orchestration.RunResult result)
    {
        var total = 0m;

        foreach (var execution in result.Executions)
        {
            if (execution.InputTokens == 0 && execution.OutputTokens == 0)
            {
                continue;
            }

            if (execution.Model is null)
            {
                return null;
            }

            var cost = ModelPricing.EstimateCostUsd(
                execution.Model, execution.InputTokens, execution.OutputTokens);

            if (cost is null)
            {
                return null;
            }

            total += cost.Value;
        }

        return total;
    }
}
