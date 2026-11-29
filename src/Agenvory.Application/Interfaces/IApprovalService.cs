using Agenvory.Domain.Enums;

namespace Agenvory.Application.Interfaces;

/// <summary>
/// The queue of actions a human was asked about.
/// </summary>
/// <remarks>
/// <para>
/// <b>This records decisions; it does not act on them.</b> A tool that needs approval
/// is still refused at the moment it is called, an approval granted afterwards does not
/// go back and run it, and nothing re-enters a finished run. Approving is a decision
/// written down, not a thing that happens.
/// </para>
/// <para>
/// That is a real limitation, not an oversight. Executing on approval means a run that
/// can pause at the call and resume after the answer, which means persisting enough of
/// the orchestrator's state to continue from — architecture, not a missing endpoint.
/// Until that exists, what this gives an operator is the audit half: what was blocked,
/// for which run, with what input, and what was decided. Every message this produces
/// says so, because a queue that looks like it authorizes something and does not is
/// worse than no queue.
/// </para>
/// <para>
/// Tenant-scoped like everything else: <c>approvals</c> carries an organization id and
/// the query filter applies.
/// </para>
/// </remarks>
public interface IApprovalService
{
    /// <summary>
    /// Records that an action was refused pending a human answer.
    /// </summary>
    /// <remarks>
    /// Called by <c>ToolExecutor</c> on the refusal path. Returns null when the request
    /// could not be written — losing the row is bad, failing the caller's tool call
    /// because of it is worse, which is how the audit recorder beside it behaves too.
    /// </remarks>
    Task<ApprovalRequest?> RequestAsync(
        NewApprovalRequest request,
        CancellationToken cancellationToken);

    /// <summary>The queue, newest first. Null status means every status.</summary>
    Task<IReadOnlyList<ApprovalRequest>> ListAsync(
        ApprovalStatus? status,
        int limit,
        CancellationToken cancellationToken);

    Task<ApprovalRequest?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Answers a pending request.
    /// </summary>
    /// <returns>
    /// The updated request, or null if this tenant has no such pending request — which
    /// covers both "no such id" and "somebody already answered it".
    /// </returns>
    Task<ApprovalRequest?> DecideAsync(
        Guid id,
        bool approved,
        Guid? decidedBy,
        string? note,
        CancellationToken cancellationToken);
}

/// <param name="ToolName">
/// The tool that was refused. Kept separate from the description so the queue can be
/// read by tool without parsing prose.
/// </param>
/// <param name="ActionPayload">
/// The input the model asked for, as JSON. The point of the record: an operator
/// deciding whether this should have been allowed needs to see what was actually
/// requested, not a summary of it.
/// </param>
public sealed record NewApprovalRequest(
    Guid RunId,
    string ToolName,
    string? AgentName,
    string ActionDescription,
    string? ActionPayload
);

public sealed record ApprovalRequest(
    Guid Id,
    Guid RunId,
    string ActionDescription,
    string? ActionPayload,
    ApprovalStatus Status,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionNote,
    DateTimeOffset CreatedAt
);
