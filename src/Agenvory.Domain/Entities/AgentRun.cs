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

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CompletedAt { get; set; }

    public ICollection<AgentExecution> Executions { get; set; } = new List<AgentExecution>();
}
