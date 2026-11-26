namespace Agenvory.Domain.Entities;

/// <summary>
/// A customer organization — the tenant boundary. Every tenant-owned row carries this
/// id, and every query is filtered by it.
/// </summary>
public class Organization
{
    /// <summary>
    /// The organization used before authentication exists, seeded by the initial
    /// migration. Milestone 11 resolves the real organization from the caller's token
    /// and this becomes just another row.
    /// </summary>
    public static readonly Guid DefaultOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-000000000001");

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<OrganizationMember> Members { get; set; } = new List<OrganizationMember>();
}
