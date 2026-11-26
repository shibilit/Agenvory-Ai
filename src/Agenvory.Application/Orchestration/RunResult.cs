using Agenvory.Domain.Enums;

namespace Agenvory.Application.Orchestration;

/// <summary>
/// Everything one multi-agent run produced. Mirrors what Milestone 5 will persist to
/// <c>agent_runs</c> and <c>agent_executions</c>.
/// </summary>
/// <param name="ReviewApproved">
/// Null when the plan had no reviewer task. False when the Reviewer still wanted
/// changes after the last allowed revision round — the deliverable exists but did not
/// pass, and the caller is told rather than left to assume it did.
/// </param>
public sealed record RunResult(
    Guid RunId,
    RunStatus Status,
    string Goal,
    string FinalOutput,
    IReadOnlyList<TaskExecution> Executions,
    int InputTokens,
    int OutputTokens,
    long DurationMs,
    int ReviewIterations,
    bool? ReviewApproved = null,
    string? FailureReason = null,
    TaskPlan? Plan = null
)
{
    public int TotalTokens => InputTokens + OutputTokens;
}

/// <summary>
/// One task's execution within a run.
/// </summary>
/// <param name="Attempts">
/// How many times the agent was called for this task. Greater than one means a
/// retryable failure was retried.
/// </param>
public sealed record TaskExecution(
    string TaskId,
    string Agent,
    string Description,
    ExecutionStatus Status,
    int Order,
    string Output,
    string? FailureReason = null,
    int InputTokens = 0,
    int OutputTokens = 0,
    string? Model = null,
    long DurationMs = 0,
    int Attempts = 0
);

/// <summary>
/// The outcome of planning alone, without executing anything.
/// </summary>
public sealed record PlanResult(
    Guid RunId,
    bool Success,
    TaskPlan? Plan,
    IReadOnlyList<string> Errors,
    string? RawPlannerOutput = null,
    int InputTokens = 0,
    int OutputTokens = 0,
    long DurationMs = 0,
    string? Model = null
);
