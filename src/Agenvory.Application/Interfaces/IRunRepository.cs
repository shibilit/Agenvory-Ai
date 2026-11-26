using Agenvory.Application.Orchestration;
using Agenvory.Domain.Entities;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// Persists runs and reads them back.
/// </summary>
/// <remarks>
/// A run is written in two steps. The row is created before any agent executes, so
/// usage records produced during the run have a run to point at and the run is visible
/// while it is still going; it is updated once when the run ends. Milestone 8 moves
/// both calls into the Worker and updates the row as each task finishes.
/// </remarks>
public interface IRunRepository
{
    /// <summary>
    /// Creates the run row with <see cref="Domain.Enums.RunStatus.Running"/>.
    /// </summary>
    Task StartAsync(
        Guid runId,
        string userInput,
        Guid? conversationId,
        Guid? userId,
        CancellationToken cancellationToken);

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
