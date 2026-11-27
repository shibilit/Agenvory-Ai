using Agenvory.Domain.Enums;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// The durable queue of runs waiting to execute, from a tenant's point of view.
/// </summary>
/// <remarks>
/// Backed by the <c>agent_runs</c> table itself rather than a separate broker. The run
/// row is the queue entry, so claiming work and recording its result happen against one
/// row in one transaction — a separate queue could acknowledge a job whose result never
/// landed, or lose a job whose result did. An in-memory queue was never an option: a
/// process restart would drop accepted work.
/// </remarks>
public interface IRunQueue
{
    /// <summary>
    /// Accepts a run for execution.
    /// </summary>
    /// <remarks>
    /// Idempotent on the run id. A caller that retries with the same id — a client
    /// retrying a timed-out POST, say — gets the existing run back rather than a second
    /// one, because accepting the same work twice is worse than rejecting it.
    /// </remarks>
    Task<EnqueueResult> EnqueueAsync(
        Guid runId,
        string userInput,
        Guid? conversationId,
        Guid? userId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Asks for a run to stop.
    /// </summary>
    /// <remarks>
    /// A queued run is cancelled outright, since nothing has started. A running one is
    /// flagged, because stopping it is up to the worker that holds it.
    /// </remarks>
    Task<CancelOutcome> RequestCancellationAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Whether cancellation has been asked for, polled during execution.</summary>
    Task<bool> IsCancellationRequestedAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>
    /// Settles a run that ended without the orchestrator returning a result — it threw,
    /// or it was cancelled.
    /// </summary>
    Task SettleAsync(
        Guid runId,
        RunStatus status,
        string failureReason,
        CancellationToken cancellationToken);
}

/// <summary>
/// The queue from a worker's point of view: claiming work and recovering it.
/// </summary>
/// <remarks>
/// Separate from <see cref="IRunQueue"/> because these operations are deliberately
/// cross-tenant — one worker serves every organization — while everything on
/// <see cref="IRunQueue"/> is scoped to one. Keeping them apart means the cross-tenant
/// implementation never holds a tenant-filtered database context, so a LINQ query added
/// here later cannot silently return nothing because the filter did not match.
/// </remarks>
public interface IRunDispatcher
{
    /// <summary>
    /// Takes the oldest queued run across all organizations, or null when there is
    /// nothing to do. The claim is atomic: two workers polling at once never get the
    /// same run.
    /// </summary>
    Task<ClaimedRun?> ClaimNextAsync(string workerId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns runs whose worker went away to the queue, or fails them once they have
    /// used up their attempts.
    /// </summary>
    /// <returns>How many rows were reclaimed or failed.</returns>
    Task<int> RecoverAbandonedAsync(CancellationToken cancellationToken);
}

/// <param name="AlreadyQueued">
/// True when this run id was already known, so nothing new was accepted.
/// </param>
public sealed record EnqueueResult(Guid RunId, RunStatus Status, bool AlreadyQueued);

/// <param name="OrganizationId">
/// The tenant the run belongs to. A worker claims across every organization, so the
/// claim itself cannot be tenant-filtered — but everything the run then does must be
/// scoped to this id, or a run would write its results into the wrong tenant.
/// </param>
/// <param name="Attempt">
/// Which attempt this is, starting at 1. Above 1 means an earlier attempt was abandoned.
/// </param>
public sealed record ClaimedRun(
    Guid RunId,
    Guid OrganizationId,
    string UserInput,
    int Attempt
);

public enum CancelOutcome
{
    /// <summary>No run with that id belongs to this organization.</summary>
    NotFound,

    /// <summary>It had not started, so it is now Cancelled.</summary>
    CancelledImmediately,

    /// <summary>It is running; the worker has been asked to stop.</summary>
    CancellationRequested,

    /// <summary>It had already finished, so there was nothing to cancel.</summary>
    AlreadyFinished
}
