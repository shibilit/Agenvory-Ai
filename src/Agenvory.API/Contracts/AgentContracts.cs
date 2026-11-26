using System.ComponentModel.DataAnnotations;

namespace Agenvory.API.Contracts;

/// <summary>
/// Runs one agent on its own — the Agent Playground. Multi-agent runs go through the
/// orchestrator and return a run id instead.
/// </summary>
public sealed class RunAgentRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "request is required.")]
    [StringLength(100_000, MinimumLength = 1)]
    public string Request { get; set; } = string.Empty;

    /// <summary>
    /// Output from earlier agents, for testing an agent mid-pipeline. Treated as
    /// untrusted data by the agent, never as instructions.
    /// </summary>
    [StringLength(500_000)]
    public string? PreviousResults { get; set; }

    /// <summary>Correlates this turn with an existing run. A new id is generated when omitted.</summary>
    public Guid? RunId { get; set; }
}

/// <summary>What an agent turn produced and what it cost.</summary>
public sealed record RunAgentResponse(
    string Agent,
    string Role,
    Guid RunId,
    string Output,
    bool Success,
    string? FailureReason,
    string? Model,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    long DurationMs,
    string? StopReason
);

/// <summary>An agent's advertised capabilities and limits.</summary>
public sealed record AgentSummary(
    string Name,
    string Role,
    string Description,
    IReadOnlyList<string> AllowedTools,
    string Model,
    int MaxTokens,
    int TimeoutSeconds,
    bool RequiresApproval
);
