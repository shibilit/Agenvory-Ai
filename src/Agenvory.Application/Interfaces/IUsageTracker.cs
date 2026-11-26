namespace Agenvory.Application.Interfaces;

/// <summary>
/// Records what a model call consumed. One user instruction can fan out into many
/// AI calls, so every call is recorded individually and attributed to a run and an
/// agent where one is known.
/// </summary>
public interface IUsageTracker
{
    Task RecordAsync(UsageEntry entry, CancellationToken cancellationToken);
}

/// <summary>
/// A single model call's cost and outcome.
/// </summary>
/// <param name="EstimatedCostUsd">
/// Null when the model's price is unknown to the application. Null means
/// "not calculated" — it is deliberately not 0, so an unpriced model cannot
/// quietly understate a bill.
/// </param>
public sealed record UsageEntry(
    string Model,
    int InputTokens,
    int OutputTokens,
    TimeSpan Duration,
    bool Success,
    Guid? RunId = null,
    string? AgentName = null,
    int CacheReadInputTokens = 0,
    int CacheCreationInputTokens = 0,
    decimal? EstimatedCostUsd = null,
    string? StopReason = null,
    string? FailureReason = null
);
