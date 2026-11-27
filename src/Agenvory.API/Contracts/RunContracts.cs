using System.ComponentModel.DataAnnotations;

namespace Agenvory.API.Contracts;

/// <summary>
/// Starts a multi-agent run from one natural-language request.
/// </summary>
public sealed class StartRunRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "message is required.")]
    [StringLength(100_000, MinimumLength = 1)]
    public string Message { get; set; } = string.Empty;

    /// <summary>Correlates this run with an existing id. A new one is generated when omitted.</summary>
    public Guid? RunId { get; set; }

    /// <summary>Attaches the run to a conversation.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>
    /// Who asked. Supplied by the caller until Milestone 11 takes it from the
    /// authenticated principal instead.
    /// </summary>
    public Guid? UserId { get; set; }
}

/// <summary>
/// A finished run: the deliverable, every agent execution, and what it cost.
/// </summary>
/// <param name="ReviewApproved">
/// Null when the plan had no reviewer step. False when the Reviewer still wanted
/// changes after the last allowed revision round — the output exists but did not pass.
/// </param>
public sealed record RunResponse(
    Guid RunId,
    string Status,
    string Goal,
    string FinalOutput,
    bool? ReviewApproved,
    int ReviewIterations,
    string? FailureReason,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    long DurationMs,
    IReadOnlyList<ExecutionResponse> Executions
);

/// <summary>
/// The acknowledgement for an accepted run.
/// </summary>
/// <remarks>
/// A run is accepted, not performed: the Worker executes it. Poll
/// <c>GET /api/v1/runs/{id}</c> for progress and the result.
/// </remarks>
/// <param name="AlreadyQueued">
/// True when this run id was already known, so nothing new was accepted. Lets a client
/// retry a timed-out request without starting a second run.
/// </param>
public sealed record RunAcceptedResponse(
    Guid RunId,
    string Status,
    bool AlreadyQueued,
    string Message
);

/// <summary>The outcome of asking for a run to stop.</summary>
public sealed record CancelRunResponse(
    Guid RunId,
    string Outcome,
    string Message
);

/// <summary>A run in the history list, without its executions or output.</summary>
public sealed record RunSummaryResponse(
    Guid RunId,
    string Status,
    string? Goal,
    string UserInput,
    bool? ReviewApproved,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    long DurationMs,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt
);

/// <summary>One agent execution inside a run.</summary>
public sealed record ExecutionResponse(
    int Order,
    string TaskId,
    string Agent,
    string Description,
    string Status,
    string Output,
    string? FailureReason,
    int InputTokens,
    int OutputTokens,
    string? Model,
    long DurationMs,
    int Attempts
);

/// <summary>The validated plan for a request, without executing it.</summary>
public sealed record PlanResponse(
    Guid RunId,
    bool Valid,
    string? Goal,
    IReadOnlyList<PlanTaskResponse> Tasks,
    IReadOnlyList<IReadOnlyList<string>> ExecutionLevels,
    IReadOnlyList<string> Errors,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    long DurationMs
);

public sealed record PlanTaskResponse(
    string Id,
    string Agent,
    string Description,
    IReadOnlyList<string> DependsOn
);

/// <summary>
/// Token and cost totals over a window.
/// </summary>
/// <param name="EstimatedCostUsd">
/// Null when any call in the window used a model this application cannot price — a
/// partial sum presented as the total would understate the bill.
/// </param>
public sealed record UsageResponse(
    DateTimeOffset From,
    DateTimeOffset To,
    int Calls,
    int FailedCalls,
    int InputTokens,
    int OutputTokens,
    int TotalTokens,
    decimal? EstimatedCostUsd,
    IReadOnlyList<ModelUsageResponse> ByModel
);

public sealed record ModelUsageResponse(
    string Model,
    int Calls,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd
);
