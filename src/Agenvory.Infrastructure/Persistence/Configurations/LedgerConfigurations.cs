using Agenvory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Agenvory.Infrastructure.Persistence.Configurations;

public sealed class UsageRecordConfiguration : IEntityTypeConfiguration<UsageRecord>
{
    public void Configure(EntityTypeBuilder<UsageRecord> builder)
    {
        builder.ToTable("usage_records");

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Model).HasMaxLength(150).IsRequired();
        builder.Property(u => u.AgentName).HasMaxLength(100);
        builder.Property(u => u.StopReason).HasMaxLength(50);
        builder.Property(u => u.FailureReason);
        builder.Property(u => u.EstimatedCostUsd).HasPrecision(18, 8);
        builder.Property(u => u.CreatedAt).IsRequired();

        // agent_run_id is an indexed correlation column, deliberately NOT a foreign key.
        // This ledger must accept every model call, including calls that belong to no
        // persisted run — the single-completion endpoint, the agent playground, and
        // anything ad hoc. A hard FK would reject those writes, and since a failed usage
        // write is swallowed so it cannot break a user's request, the result would be
        // silently lost billing data. The ledger also has to outlive the runs it
        // references, so cascade behaviour is not wanted either.
        builder.HasIndex(u => new { u.OrganizationId, u.CreatedAt });
        builder.HasIndex(u => u.AgentRunId);
        builder.HasIndex(u => new { u.OrganizationId, u.Model });

        builder.BelongsToOrganization(u => u.OrganizationId);
    }
}

public sealed class ApprovalConfiguration : IEntityTypeConfiguration<Approval>
{
    public void Configure(EntityTypeBuilder<Approval> builder)
    {
        builder.ToTable("approvals");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.ActionDescription).IsRequired();
        builder.Property(a => a.ActionPayload).HasColumnType("jsonb");
        builder.Property(a => a.DecisionNote);

        builder.Property(a => a.Status)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(a => a.CreatedAt).IsRequired();

        builder.HasOne(a => a.AgentRun)
            .WithMany()
            .HasForeignKey(a => a.AgentRunId)
            .OnDelete(DeleteBehavior.Cascade);

        // The approvals queue: what is waiting on a human in this organization.
        builder.HasIndex(a => new { a.OrganizationId, a.Status });
        builder.HasIndex(a => a.AgentRunId);

        builder.BelongsToOrganization(a => a.OrganizationId);
    }
}

public sealed class MemoryConfiguration : IEntityTypeConfiguration<Memory>
{
    public void Configure(EntityTypeBuilder<Memory> builder)
    {
        builder.ToTable("memories");

        builder.HasKey(m => m.Id);

        builder.Property(m => m.Content).IsRequired();
        builder.Property(m => m.Category).HasMaxLength(100);
        builder.Property(m => m.Metadata).HasColumnType("jsonb");
        builder.Property(m => m.CreatedAt).IsRequired();

        builder.Property(m => m.Source)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.HasIndex(m => new { m.OrganizationId, m.Category });
        builder.HasIndex(m => new { m.OrganizationId, m.ExpiresAt });
        builder.HasIndex(m => m.CreatedByRunId);

        // The full-text search column is a stored generated tsvector with a GIN index,
        // added by raw SQL in the migration rather than mapped here. EF would need
        // NpgsqlTsVector on the entity to map it, and a vendor type has no business in
        // the Domain layer — so the column stays unmapped and the ranked search is a
        // parameterized raw query in PostgresMemoryService.

        builder.BelongsToOrganization(m => m.OrganizationId);
    }
}
