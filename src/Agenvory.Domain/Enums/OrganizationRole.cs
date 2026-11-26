namespace Agenvory.Domain.Enums;

/// <summary>
/// A user's role within one organization. Stored as text, so adding a role does not
/// renumber the existing rows.
/// </summary>
public enum OrganizationRole
{
    Member = 0,
    Admin = 1,
    Owner = 2
}
