using Agenvory.Application.Interfaces;

namespace Agenvory.IntegrationTests.Fakes;

/// <summary>
/// Returns a canned usage summary so the usage endpoint's shape can be tested without a
/// database. The real aggregation, including its null-cost rule, is verified against
/// PostgreSQL in the persistence tests.
/// </summary>
public sealed class StubUsageRepository : IUsageRepository
{
    public DateTimeOffset? RequestedFrom { get; private set; }

    public DateTimeOffset? RequestedTo { get; private set; }

    public UsageSummary? Summary { get; set; }

    public Task<UsageSummary> GetSummaryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        RequestedFrom = from;
        RequestedTo = to;

        return Task.FromResult(Summary ?? new UsageSummary(
            From: from,
            To: to,
            Calls: 3,
            FailedCalls: 1,
            InputTokens: 150,
            OutputTokens: 300,
            EstimatedCostUsd: 0.0066m,
            ByModel:
            [
                new ModelUsage("claude-opus-5-5", 2, 100, 200, 0.0044m),
                new ModelUsage("claude-sonnet-5-5", 1, 50, 100, 0.0011m),
            ]));
    }

    public void Reset()
    {
        RequestedFrom = null;
        RequestedTo = null;
        Summary = null;
    }
}
