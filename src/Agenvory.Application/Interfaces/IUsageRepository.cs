namespace Agenvory.Application.Interfaces;

/// <summary>
/// Reads the usage ledger. Writes go through <see cref="IUsageTracker"/>.
/// </summary>
public interface IUsageRepository
{
    /// <summary>
    /// Totals for this tenant over a window, broken down by model.
    /// </summary>
    Task<UsageSummary> GetSummaryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);
}

/// <param name="EstimatedCostUsd">
/// Null when any call in the window used a model this application cannot price. A
/// partial sum presented as the total would understate the bill.
/// </param>
public sealed record UsageSummary(
    DateTimeOffset From,
    DateTimeOffset To,
    int Calls,
    int FailedCalls,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    IReadOnlyList<ModelUsage> ByModel
)
{
    public int TotalTokens => InputTokens + OutputTokens;
}

public sealed record ModelUsage(
    string Model,
    int Calls,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd
);
