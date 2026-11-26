using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// Maps a user into an organization with a role. Composite key of both ids, so a user
/// cannot hold two roles in the same organization.
/// </summary>
public class OrganizationMember
{
    public Guid OrganizationId { get; set; }

    public Organization? Organization { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public OrganizationRole Role { get; set; } = OrganizationRole.Member;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
