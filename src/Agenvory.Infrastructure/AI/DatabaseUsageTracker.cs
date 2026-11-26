using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Agenvory.Infrastructure.AI;

/// <summary>
/// Writes every model call to the <c>usage_records</c> ledger, and logs it.
/// </summary>
/// <remarks>
/// This replaces the log-only tracker from Milestone 2. The log line is kept because it
/// is what you read while watching a run; the row is what per-organization budgets and
/// billing are built on.
/// </remarks>
public sealed class DatabaseUsageTracker : IUsageTracker
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly ILogger<DatabaseUsageTracker> _logger;

    public DatabaseUsageTracker(
        AppDbContext context,
        ITenantContext tenant,
        ILogger<DatabaseUsageTracker> logger)
    {
        _context = context;
        _tenant = tenant;
        _logger = logger;
    }

    public async Task RecordAsync(UsageEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        _logger.LogInformation(
            "AI usage: model={Model} agent={AgentName} run={RunId} in={InputTokens} out={OutputTokens} " +
            "cost={EstimatedCostUsd} ms={DurationMs} success={Success} stop={StopReason} failure={FailureReason}",
            entry.Model,
            entry.AgentName ?? "(none)",
            entry.RunId,
            entry.InputTokens,
            entry.OutputTokens,
            entry.EstimatedCostUsd?.ToString("F6") ?? "unpriced",
            (long)entry.Duration.TotalMilliseconds,
            entry.Success,
            entry.StopReason ?? "(none)",
            entry.FailureReason ?? "(none)");

        _context.UsageRecords.Add(new UsageRecord
        {
            OrganizationId = _tenant.OrganizationId,
            AgentRunId = entry.RunId,
            AgentName = entry.AgentName,
            Model = entry.Model,
            InputTokens = entry.InputTokens,
            OutputTokens = entry.OutputTokens,
            CacheReadInputTokens = entry.CacheReadInputTokens,
            CacheCreationInputTokens = entry.CacheCreationInputTokens,
            EstimatedCostUsd = entry.EstimatedCostUsd,
            DurationMs = (long)entry.Duration.TotalMilliseconds,
            Success = entry.Success,
            StopReason = entry.StopReason,
            FailureReason = entry.FailureReason,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        await _context.SaveChangesAsync(cancellationToken);
    }
}
