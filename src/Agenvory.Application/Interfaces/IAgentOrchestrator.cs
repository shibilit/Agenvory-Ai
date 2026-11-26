using Agenvory.Application.Orchestration;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// Coordinates a multi-agent run: plan, validate, execute in dependency order,
/// aggregate, review.
/// </summary>
public interface IAgentOrchestrator
{
    /// <summary>
    /// Produces and validates a plan without executing it. Useful for inspecting what
    /// a request would cost before committing to it.
    /// </summary>
    Task<PlanResult> PlanAsync(
        string userRequest,
        Guid? runId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Plans and executes a run.
    /// </summary>
    /// <remarks>
    /// Returns a <see cref="RunResult"/> whose status says what happened — including
    /// <see cref="Domain.Enums.RunStatus.Failed"/> — rather than throwing. Cancellation
    /// of the run by the caller is the one condition that propagates.
    /// </remarks>
    Task<RunResult> RunAsync(
        string userRequest,
        Guid? runId,
        CancellationToken cancellationToken);
}
