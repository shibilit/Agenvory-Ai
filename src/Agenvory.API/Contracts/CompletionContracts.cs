using System.ComponentModel.DataAnnotations;

namespace Agenvory.API.Contracts;

/// <summary>
/// A single model call. This endpoint exists to prove the provider end to end; agents
/// and runs get their own endpoints in later milestones.
/// </summary>
public sealed class CompletionRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "message is required.")]
    [StringLength(100_000, MinimumLength = 1)]
    public string Message { get; set; } = string.Empty;

    /// <summary>Optional system prompt. Agents supply their own role prompt here.</summary>
    [StringLength(100_000)]
    public string? SystemPrompt { get; set; }

    /// <summary>Overrides the configured default model.</summary>
    [StringLength(150)]
    public string? Model { get; set; }

    [Range(256, 32_000)]
    public int? MaxTokens { get; set; }
}

/// <summary>
/// The model's reply plus what the call consumed.
/// </summary>
/// <param name="Refused">
/// True when a safety classifier declined the request. The call succeeded and was
/// billed, but <paramref name="Content"/> is empty — callers must check this rather
/// than treating the response as an answer.
/// </param>
/// <param name="Truncated">True when the output cap was hit and the reply is cut off.</param>
public sealed record CompletionResponse(
    string Content,
    string Model,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    long DurationMs,
    string? StopReason,
    bool Refused,
    bool Truncated
);
