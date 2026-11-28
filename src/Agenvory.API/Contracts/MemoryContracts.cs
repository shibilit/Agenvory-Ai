using System.ComponentModel.DataAnnotations;

namespace Agenvory.API.Contracts;

/// <summary>
/// Records a memory by hand. Everything written through this endpoint is attributed to
/// <c>Operator</c> — the source is not a field a caller can set, because provenance that
/// the writer chooses is not provenance.
/// </summary>
public sealed class CreateMemoryRequest
{
    [Required(AllowEmptyStrings = false, ErrorMessage = "content is required.")]
    [StringLength(10_000, MinimumLength = 1)]
    public string Content { get; set; } = string.Empty;

    /// <summary>A short grouping label, e.g. "pricing".</summary>
    [StringLength(100)]
    public string? Category { get; set; }

    /// <summary>Arbitrary structured metadata. Must be valid JSON.</summary>
    [StringLength(100_000)]
    public string? Metadata { get; set; }

    /// <summary>
    /// When this stops being recalled. Omit for a fact with no expiry.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <param name="Source">
/// Where this came from: <c>Operator</c>, <c>Agent</c> or <c>System</c>. An
/// agent-written memory was not confirmed by a person.
/// </param>
/// <param name="CreatedByRunId">The run that wrote this, when an agent did.</param>
/// <param name="Expired">
/// True when <paramref name="ExpiresAt"/> has passed. Such a memory is still readable
/// here — it is only recall that stops returning it.
/// </param>
public sealed record MemoryResponse(
    Guid Id,
    string Content,
    string? Category,
    string? Metadata,
    string Source,
    Guid? CreatedByRunId,
    DateTimeOffset? ExpiresAt,
    bool Expired,
    DateTimeOffset CreatedAt
);

/// <param name="Rank">
/// The relevance score. Zero when the search had no terms to match on and the most
/// recent memories were returned instead.
/// </param>
public sealed record MemoryMatchResponse(MemoryResponse Memory, double Rank);

public sealed record MemorySearchResponse(
    string Query,
    int Count,
    IReadOnlyList<MemoryMatchResponse> Matches
);
