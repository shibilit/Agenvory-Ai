namespace Agenvory.Domain.Entities;

/// <summary>
/// A durable fact an organization's agents can recall across runs. Tenant-owned:
/// memory must never cross an organization boundary.
/// </summary>
public class Memory
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public string Content { get; set; } = string.Empty;

    public string? Category { get; set; }

    /// <summary>Arbitrary structured metadata, as JSONB.</summary>
    public string? Metadata { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
