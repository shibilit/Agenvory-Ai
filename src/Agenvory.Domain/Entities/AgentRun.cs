using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// One end-to-end multi-agent workflow triggered by a user request.
/// </summary>
public class AgentRun
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public Guid? ConversationId { get; set; }

    public Guid? UserId { get; set; }

    public string UserInput { get; set; } = string.Empty;

    /// <summary>What the Planner said done looks like.</summary>
    public string? Goal { get; set; }

    /// <summary>The deliverable. Null until the run produces one.</summary>
    public string? FinalOutput { get; set; }

    public RunStatus Status { get; set; } = RunStatus.Pending;

    /// <summary>
    /// The validated task plan, as JSONB. Kept so a run can be explained after the
    /// fact and drawn as a graph without re-asking the model.
    /// </summary>
    public string? PlanJson { get; set; }

    /// <summary>
    /// Null when the plan had no reviewer step; false when the Reviewer still wanted
    /// changes after the last allowed revision round.
    /// </summary>
    public bool? ReviewApproved { get; set; }

    public int ReviewIterations { get; set; }

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public decimal? EstimatedCostUsd { get; set; }

    public long DurationMs { get; set; }

    public string? FailureReason { get; set; }

    // ---- queue state -------------------------------------------------------
    // The run row is also its own queue entry. A separate queue would mean the
    // job and its result could disagree after a crash; here they are one row and
    // one transaction.

    /// <summary>
    /// When a worker took this run. Null while queued. Together with the lease
    /// period this is what makes a crashed worker's run recoverable: a run still
    /// claimed after the lease expires is assumed abandoned.
    /// </summary>
    public DateTimeOffset? ClaimedAt { get; set; }

    /// <summary>Which worker instance holds it, for diagnosis.</summary>
    public string? ClaimedBy { get; set; }

    /// <summary>
    /// How many times a worker has claimed this run. Above one means an earlier
    /// attempt was abandoned and reclaimed.
    /// </summary>
    public int AttemptCount { get; set; }

    /// <summary>
    /// Set by the cancel endpoint. Cancellation is cooperative: the worker
    /// notices and stops, because nothing here can reach into another process
    /// and halt it.
    /// </summary>
    public bool CancelRequested { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>When execution actually began, as opposed to when it was queued.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public ICollection<AgentExecution> Executions { get; set; } = new List<AgentExecution>();
}
