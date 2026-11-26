using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// A single agent's turn within a run, in dependency-resolved order.
/// </summary>
public class AgentExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public Guid AgentRunId { get; set; }

    public AgentRun? AgentRun { get; set; }

    /// <summary>
    /// The agent that ran, by name. Required, because the built-in agents are defined
    /// in code and have no row in <c>agents</c> to point at.
    /// </summary>
    public string AgentName { get; set; } = string.Empty;

    /// <summary>
    /// Set only when a database-configured agent ran. Null for a built-in.
    /// </summary>
    public Guid? AgentId { get; set; }

    public Agent? Agent { get; set; }

    /// <summary>The plan task this execution carried out.</summary>
    public string TaskId { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string? Output { get; set; }

    public ExecutionStatus Status { get; set; } = ExecutionStatus.Pending;

    public int ExecutionOrder { get; set; }

    public string? FailureReason { get; set; }

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public string? Model { get; set; }

    public long DurationMs { get; set; }

    /// <summary>Above 1 means a retryable failure was retried.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}
