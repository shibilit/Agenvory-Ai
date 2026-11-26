namespace Agenvory.Domain.Entities;

/// <summary>
/// An application user. Not tenant-owned: one user can belong to several
/// organizations through <see cref="OrganizationMember"/>.
/// </summary>
public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Email { get; set; } = string.Empty;

    public string? FullName { get; set; }

    /// <summary>
    /// A hash, never a password. Milestone 11 writes this through a real identity
    /// system; nothing else in the codebase may set it.
    /// </summary>
    public string? PasswordHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<OrganizationMember> Memberships { get; set; } = new List<OrganizationMember>();
}
