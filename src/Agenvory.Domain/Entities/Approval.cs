using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// A human approval request for an action with real-world effects. The action does not
/// run until someone answers, and both the request and the answer are kept as the
/// audit trail.
/// </summary>
public class Approval
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public Guid AgentRunId { get; set; }

    public AgentRun? AgentRun { get; set; }

    /// <summary>
    /// What would happen, written for the person deciding — not a payload dump.
    /// </summary>
    public string ActionDescription { get; set; } = string.Empty;

    /// <summary>The exact action to be taken, as JSONB, for the audit record.</summary>
    public string? ActionPayload { get; set; }

    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>Why it was rejected, when it was.</summary>
    public string? DecisionNote { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
