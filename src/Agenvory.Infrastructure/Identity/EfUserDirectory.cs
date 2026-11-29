using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Agenvory.Infrastructure.Identity;

/// <inheritdoc cref="IUserDirectory"/>
/// <remarks>
/// <para>
/// Reads <c>users</c>, <c>organizations</c> and <c>organization_members</c>, none of
/// which carry a tenant filter — <c>users</c> and <c>organizations</c> because a user
/// spans organizations and an organization *is* the tenant, and
/// <c>organization_members</c> because it is the table that answers which tenant a
/// caller may have in the first place.
/// </para>
/// <para>
/// That makes this the one place in the system that reads across tenants by design, so
/// every query here is keyed on an id the caller already proved they hold: a user id
/// from a validated token, or an email plus the password that matches it. Nothing here
/// lists users, and nothing takes a search term.
/// </para>
/// </remarks>
public sealed class EfUserDirectory : IUserDirectory
{
    private readonly AppDbContext _context;

    public EfUserDirectory(AppDbContext context) => _context = context;

    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken) =>
        _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

    public async Task<AuthenticatedUser> RegisterAsync(
        string email,
        string passwordHash,
        string? fullName,
        string organizationName,
        CancellationToken cancellationToken)
    {
        var user = new User
        {
            Email = email,
            FullName = string.IsNullOrWhiteSpace(fullName) ? null : fullName.Trim(),
            PasswordHash = passwordHash,
        };

        var organization = new Organization
        {
            Name = string.IsNullOrWhiteSpace(organizationName)
                ? $"{email}'s organization"
                : organizationName.Trim(),
        };

        var membership = new OrganizationMember
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            // Whoever creates the organization owns it. There is nobody else yet who
            // could be given the role, and an organization with no owner cannot invite
            // one.
            Role = OrganizationRole.Owner,
        };

        // Add each explicitly rather than through navigation properties: Guid keys are
        // ValueGeneratedNever here, and EF treats a non-default key reached through a
        // tracked parent as an existing row to UPDATE. See the persistence notes.
        _context.Users.Add(user);
        _context.Organizations.Add(organization);
        _context.OrganizationMembers.Add(membership);

        await _context.SaveChangesAsync(cancellationToken);

        return new AuthenticatedUser(
            user.Id, user.Email, user.FullName,
            organization.Id, organization.Name, membership.Role);
    }

    public async Task<IReadOnlyList<Membership>> ListMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await _context.OrganizationMembers
            .AsNoTracking()
            // organization_members is filtered through its organization, and there is no
            // tenant bound during sign-in, so the filter is ignored here deliberately.
            // The query is keyed on the user id the caller just authenticated as.
            .IgnoreQueryFilters()
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new Membership(
                m.OrganizationId,
                m.Organization!.Name,
                m.Role))
            .ToListAsync(cancellationToken);

    public Task<Membership?> FindMembershipAsync(
        Guid userId,
        Guid organizationId,
        CancellationToken cancellationToken) =>
        _context.OrganizationMembers
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(m => m.UserId == userId && m.OrganizationId == organizationId)
            .Select(m => new Membership(m.OrganizationId, m.Organization!.Name, m.Role))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task UpdatePasswordHashAsync(
        Guid userId,
        string hash,
        CancellationToken cancellationToken)
    {
        var user = await _context.Users.FirstOrDefaultAsync(
            u => u.Id == userId, cancellationToken);

        if (user is null)
        {
            return;
        }

        user.PasswordHash = hash;
        await _context.SaveChangesAsync(cancellationToken);
    }
}
