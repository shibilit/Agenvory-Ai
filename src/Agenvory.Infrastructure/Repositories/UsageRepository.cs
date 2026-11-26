using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Agenvory.Infrastructure.Repositories;

/// <inheritdoc cref="IUsageRepository"/>
public sealed class UsageRepository : IUsageRepository
{
    private readonly AppDbContext _context;

    public UsageRepository(AppDbContext context) => _context = context;

    public async Task<UsageSummary> GetSummaryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        // Tenant-filtered by the context's query filter, not by a Where clause here.
        var query = _context.UsageRecords
            .AsNoTracking()
            .Where(u => u.CreatedAt >= from && u.CreatedAt < to);

        var perModel = await query
            .GroupBy(u => u.Model)
            .Select(group => new
            {
                Model = group.Key,
                Calls = group.Count(),
                InputTokens = group.Sum(u => u.InputTokens),
                OutputTokens = group.Sum(u => u.OutputTokens),
                // Counted so an unpriced call can be told apart from a free one.
                Unpriced = group.Count(u => u.EstimatedCostUsd == null),
                Cost = group.Sum(u => u.EstimatedCostUsd ?? 0m),
            })
            .OrderByDescending(row => row.InputTokens + row.OutputTokens)
            .ToListAsync(cancellationToken);

        var failedCalls = await query.CountAsync(u => !u.Success, cancellationToken);

        var byModel = perModel
            .Select(row => new ModelUsage(
                Model: row.Model,
                Calls: row.Calls,
                InputTokens: row.InputTokens,
                OutputTokens: row.OutputTokens,
                EstimatedCostUsd: row.Unpriced > 0 ? null : row.Cost))
            .ToList();

        // Null rather than a partial sum: if any call used a model we cannot price, the
        // total would understate the bill, and a wrong number is worse than none.
        decimal? total = byModel.Any(m => m.EstimatedCostUsd is null)
            ? null
            : byModel.Sum(m => m.EstimatedCostUsd ?? 0m);

        return new UsageSummary(
            From: from,
            To: to,
            Calls: byModel.Sum(m => m.Calls),
            FailedCalls: failedCalls,
            InputTokens: byModel.Sum(m => m.InputTokens),
            OutputTokens: byModel.Sum(m => m.OutputTokens),
            EstimatedCostUsd: total,
            ByModel: byModel);
    }
}
