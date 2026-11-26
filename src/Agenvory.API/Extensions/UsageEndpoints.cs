using Agenvory.API.Contracts;
using Agenvory.Application.Interfaces;

namespace Agenvory.API.Extensions;

/// <summary>
/// Token and cost reporting, read from the usage ledger.
/// </summary>
public static class UsageEndpoints
{
    public static IEndpointRouteBuilder MapUsageEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapGet("/api/v1/usage", async (
            IUsageRepository usage,
            CancellationToken cancellationToken,
            DateTimeOffset? from = null,
            DateTimeOffset? to = null) =>
        {
            // Default window: the last 30 days, ending now.
            var end = to ?? DateTimeOffset.UtcNow;
            var start = from ?? end.AddDays(-30);

            if (start >= end)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["from"] = ["'from' must be earlier than 'to'."],
                });
            }

            var summary = await usage.GetSummaryAsync(start, end, cancellationToken);

            return Results.Ok(new UsageResponse(
                From: summary.From,
                To: summary.To,
                Calls: summary.Calls,
                FailedCalls: summary.FailedCalls,
                InputTokens: summary.InputTokens,
                OutputTokens: summary.OutputTokens,
                TotalTokens: summary.TotalTokens,
                EstimatedCostUsd: summary.EstimatedCostUsd,
                ByModel: summary.ByModel
                    .Select(m => new ModelUsageResponse(
                        m.Model, m.Calls, m.InputTokens, m.OutputTokens, m.EstimatedCostUsd))
                    .ToList()));
        })
        .WithTags("Usage")
        .WithName("GetUsage")
        .WithSummary("Token and estimated-cost totals for this organization, by model.");

        return routes;
    }
}
