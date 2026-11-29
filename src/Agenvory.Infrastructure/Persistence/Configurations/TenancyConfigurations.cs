using System.Linq.Expressions;
using Agenvory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Agenvory.Infrastructure.Persistence.Configurations;

public sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.ToTable("organizations");

        builder.HasKey(o => o.Id);

        builder.Property(o => o.Name).HasMaxLength(200).IsRequired();
        builder.Property(o => o.CreatedAt).IsRequired();

        // Seeded so the tenant filters have a real organization to resolve to before
        // authentication exists. Milestone 11 makes this just another row.
        builder.HasData(new Organization
        {
            Id = Organization.DefaultOrganizationId,
            Name = "Default organization",
            CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });
    }
}

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Email).HasMaxLength(255).IsRequired();
        builder.Property(u => u.FullName).HasMaxLength(200);
        builder.Property(u => u.PasswordHash);
        builder.Property(u => u.CreatedAt).IsRequired();

        builder.HasIndex(u => u.Email).IsUnique();
    }
}

public sealed class OrganizationMemberConfiguration : IEntityTypeConfiguration<OrganizationMember>
{
    public void Configure(EntityTypeBuilder<OrganizationMember> builder)
    {
        builder.ToTable("organization_members");

        // Composite key: a user cannot hold two roles in one organization.
        builder.HasKey(m => new { m.OrganizationId, m.UserId });

        builder.Property(m => m.Role)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(m => m.CreatedAt).IsRequired();

        builder.HasOne(m => m.Organization)
            .WithMany(o => o.Members)
            .HasForeignKey(m => m.OrganizationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(m => m.User)
            .WithMany(u => u.Memberships)
            .HasForeignKey(m => m.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(m => m.UserId);
    }
}

public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("refresh_tokens");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.TokenHash).HasMaxLength(128).IsRequired();
        builder.Property(t => t.RevokedReason).HasMaxLength(200);
        builder.Property(t => t.ExpiresAt).IsRequired();
        builder.Property(t => t.CreatedAt).IsRequired();

        builder.HasOne(t => t.User)
            .WithMany()
            .HasForeignKey(t => t.UserId)
            // Deleting a user ends their sessions. Leaving the rows would mean a
            // refresh token outliving the account it authenticates.
            .OnDelete(DeleteBehavior.Cascade);

        // The lookup every refresh performs, and the only way a token is ever found.
        // Unique, because two rows sharing a hash would mean two live credentials that
        // revoking one does not stop.
        builder.HasIndex(t => t.TokenHash).IsUnique();

        // Revoking a whole rotation chain on reuse detection.
        builder.HasIndex(t => t.SessionId);

        builder.HasIndex(t => t.UserId);

        builder.BelongsToOrganization(t => t.OrganizationId);
    }
}

/// <summary>
/// Ties every tenant-owned table to the organization that owns it.
/// </summary>
/// <remarks>
/// <para>
/// <c>organization_id</c> is denormalized onto these tables rather than reached through
/// a parent, so the query filter and the indexes work without a join. What it was
/// missing until now is referential integrity: the column was a bare guid, so a row
/// could name an organization that does not exist and deleting one left its data
/// behind. That was harmless while a single organization was seeded and never removed;
/// Milestone 11 made organizations real and creatable, and an orphaned memory outliving
/// its tenant turned up the first time a test account was deleted.
/// </para>
/// <para>
/// Cascade, because this data belongs to the organization and has no meaning without
/// it — including <c>usage_records</c>. A billing ledger for a tenant that no longer
/// exists is not a record anyone can act on, so retention is an export-before-delete
/// problem rather than a reason to keep unreachable rows.
/// </para>
/// <para>
/// No navigation property on either side. These entities have no reason to walk to
/// their organization — the tenant comes from <c>ITenantContext</c>, never from a
/// loaded graph — and adding one would invite a query that looks tenant-scoped because
/// it joins, rather than because the filter applies.
/// </para>
/// </remarks>
internal static class TenantOwnership
{
    public static void BelongsToOrganization<T>(
        this EntityTypeBuilder<T> builder,
        Expression<Func<T, object?>> organizationId)
        where T : class =>
        builder.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(organizationId)
            .OnDelete(DeleteBehavior.Cascade);

    /// <summary>
    /// For <c>agents</c>, where null means a platform-wide agent visible to every
    /// tenant. Cascade still applies: deleting an organization removes the agents it
    /// configured and leaves the platform ones alone.
    /// </summary>
    public static void MayBelongToOrganization<T>(
        this EntityTypeBuilder<T> builder,
        Expression<Func<T, object?>> organizationId)
        where T : class =>
        builder.HasOne<Organization>()
            .WithMany()
            .HasForeignKey(organizationId)
            .OnDelete(DeleteBehavior.Cascade);
}
