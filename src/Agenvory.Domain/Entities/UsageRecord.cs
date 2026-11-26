namespace Agenvory.Domain.Entities;

/// <summary>
/// What one model call consumed. One user instruction fans out into many AI calls, so
/// each is recorded separately and attributed to a run and an agent.
/// </summary>
public class UsageRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    /// <summary>
    /// Nullable: a call made outside a run — the single-completion endpoint, or a
    /// future ad-hoc tool — still belongs in the ledger.
    /// </summary>
    public Guid? AgentRunId { get; set; }

    public string? AgentName { get; set; }

    public string Model { get; set; } = string.Empty;

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public int CacheReadInputTokens { get; set; }

    public int CacheCreationInputTokens { get; set; }

    /// <summary>
    /// Null when the model's price is unknown to this application. Null means "not
    /// calculated" — deliberately not 0, so an unpriced model cannot understate a bill.
    /// </summary>
    public decimal? EstimatedCostUsd { get; set; }

    public long DurationMs { get; set; }

    public bool Success { get; set; }

    public string? StopReason { get; set; }

    public string? FailureReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
