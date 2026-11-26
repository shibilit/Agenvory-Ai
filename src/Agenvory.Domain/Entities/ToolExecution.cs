using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// An audit record of one tool invocation: what was asked, what came back, and whether
/// it ran at all. Written for every call, including refused ones — a denied call is
/// exactly what an audit trail needs to show.
/// </summary>
/// <remarks>
/// <see cref="AgentRunId"/> and <see cref="AgentExecutionId"/> are indexed correlation
/// columns, not foreign keys, for the same reason the usage ledger has none: a tool
/// runs during an agent turn, before that turn's row exists, and the playground can
/// call a tool with no run at all. A hard key would reject those writes, and because a
/// failed audit write must not break the user's request, the record would be silently
/// lost — which defeats the point of an audit trail.
/// </remarks>
public class ToolExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public Guid? AgentRunId { get; set; }

    public Guid? AgentExecutionId { get; set; }

    /// <summary>The agent that asked for the call.</summary>
    public string? AgentName { get; set; }

    /// <summary>
    /// Claude's id for this call, so the record can be lined up with the conversation
    /// it came from.
    /// </summary>
    public string? ToolUseId { get; set; }

    /// <summary>
    /// Recorded by name rather than by foreign key, so the audit row survives the tool
    /// being renamed, deactivated or removed from the registry.
    /// </summary>
    public string ToolName { get; set; } = string.Empty;

    /// <summary>The tool input, as JSONB.</summary>
    public string? InputJson { get; set; }

    /// <summary>The tool result, as JSONB.</summary>
    public string? OutputJson { get; set; }

    public ExecutionStatus Status { get; set; } = ExecutionStatus.Pending;

    /// <summary>
    /// True when the call was refused before it ran — no permission, unknown tool,
    /// invalid input, or approval required. Distinct from a call that ran and failed,
    /// because the two mean different things to whoever reads the log.
    /// </summary>
    public bool Denied { get; set; }

    public string? FailureReason { get; set; }

    public long DurationMs { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
