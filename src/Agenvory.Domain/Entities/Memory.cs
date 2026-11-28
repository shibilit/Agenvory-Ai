using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// A durable fact an organization's agents can recall across runs. Tenant-owned:
/// memory must never cross an organization boundary.
/// </summary>
/// <remarks>
/// Every stored memory is a candidate for injection into a future prompt, which makes
/// this table more consequential than it looks. <see cref="Source"/> and
/// <see cref="CreatedByRunId"/> exist so a memory's provenance survives, and
/// <see cref="ExpiresAt"/> so a fact that was only true for a while stops being
/// recalled as though it still were.
/// </remarks>
public class Memory
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public string Content { get; set; } = string.Empty;

    public string? Category { get; set; }

    /// <summary>Arbitrary structured metadata, as JSONB.</summary>
    public string? Metadata { get; set; }

    public MemorySource Source { get; set; } = MemorySource.Operator;

    /// <summary>The run that produced this, when an agent wrote it.</summary>
    public Guid? CreatedByRunId { get; set; }

    /// <summary>
    /// When this stops being recalled. Null means it does not expire.
    /// </summary>
    /// <remarks>
    /// Expiry is applied when reading rather than by deleting rows, so an expired
    /// memory stays auditable — you can still see what an agent was told last month.
    /// </remarks>
    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
