using Agenvory.Application.Orchestration;
using Agenvory.Domain.Entities;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// Persists runs and reads them back.
/// </summary>
/// <remarks>
/// The row itself is created by <see cref="IRunQueue.EnqueueAsync"/> when the run is
/// accepted, which is also what puts it in the queue. This type updates that row once
/// the Worker has executed it, and reads runs back.
/// </remarks>
public interface IRunRepository
{
    /// <summary>
    /// Writes the finished run: its status, deliverable, plan, cost and one row per
    /// task execution.
    /// </summary>
    Task CompleteAsync(
        RunResult result,
        decimal? estimatedCostUsd,
        CancellationToken cancellationToken);

    /// <summary>The run and its executions, or null if this tenant has no such run.</summary>
    Task<AgentRun?> FindAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Recent runs for this tenant, newest first, without their executions.</summary>
    Task<IReadOnlyList<AgentRun>> ListRecentAsync(int limit, CancellationToken cancellationToken);

    /// <summary>The executions of one run, in order.</summary>
    Task<IReadOnlyList<AgentExecution>> ListExecutionsAsync(
        Guid runId,
        CancellationToken cancellationToken);
}
