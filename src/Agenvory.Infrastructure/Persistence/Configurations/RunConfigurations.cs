using Agenvory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Agenvory.Infrastructure.Persistence.Configurations;

public sealed class AgentRunConfiguration : IEntityTypeConfiguration<AgentRun>
{
    public void Configure(EntityTypeBuilder<AgentRun> builder)
    {
        builder.ToTable("agent_runs");

        builder.HasKey(r => r.Id);

        builder.Property(r => r.UserInput).IsRequired();
        builder.Property(r => r.Goal);
        builder.Property(r => r.FinalOutput);
        builder.Property(r => r.FailureReason);

        builder.Property(r => r.Status)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        // The validated plan, so a run can be explained and drawn afterwards without
        // asking the model again.
        builder.Property(r => r.PlanJson).HasColumnType("jsonb");

        builder.Property(r => r.EstimatedCostUsd).HasPrecision(18, 8);
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.Property(r => r.ClaimedBy).HasMaxLength(200);

        // The dashboard's main query: this organization's runs, newest first.
        builder.HasIndex(r => new { r.OrganizationId, r.CreatedAt });
        builder.HasIndex(r => new { r.OrganizationId, r.Status });
        builder.HasIndex(r => r.ConversationId);

        // The worker's claim query, which runs on every poll across every tenant.
        // Deliberately NOT prefixed by organization_id: a worker serves all of them,
        // so leading with the tenant would make the index useless for this scan.
        builder.HasIndex(r => new { r.Status, r.CreatedAt })
            .HasDatabaseName("ix_agent_runs_queue");

        // Finding abandoned claims: the reaper looks for Running rows whose lease has
        // expired.
        builder.HasIndex(r => new { r.Status, r.ClaimedAt })
            .HasDatabaseName("ix_agent_runs_lease");

        builder.BelongsToOrganization(r => r.OrganizationId);
    }
}

public sealed class AgentExecutionConfiguration : IEntityTypeConfiguration<AgentExecution>
{
    public void Configure(EntityTypeBuilder<AgentExecution> builder)
    {
        builder.ToTable("agent_executions");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.AgentName).HasMaxLength(100).IsRequired();
        builder.Property(e => e.TaskId).HasMaxLength(100).IsRequired();
        builder.Property(e => e.Description);
        builder.Property(e => e.Output);
        builder.Property(e => e.FailureReason);
        builder.Property(e => e.Model).HasMaxLength(150);

        builder.Property(e => e.Status)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.HasOne(e => e.AgentRun)
            .WithMany(r => r.Executions)
            .HasForeignKey(e => e.AgentRunId)
            .OnDelete(DeleteBehavior.Cascade);

        // Set null rather than cascade: deleting a configured agent must not erase the
        // history of what it did. AgentName keeps the record readable.
        builder.HasOne(e => e.Agent)
            .WithMany()
            .HasForeignKey(e => e.AgentId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(e => new { e.AgentRunId, e.ExecutionOrder });
        builder.HasIndex(e => e.OrganizationId);

        // One row per task per run: a retry or a revision updates the row rather than
        // adding another, so the history shows where each task ended up.
        builder.HasIndex(e => new { e.AgentRunId, e.TaskId }).IsUnique();

        builder.BelongsToOrganization(e => e.OrganizationId);
    }
}

public sealed class ToolExecutionConfiguration : IEntityTypeConfiguration<ToolExecution>
{
    public void Configure(EntityTypeBuilder<ToolExecution> builder)
    {
        builder.ToTable("tool_executions");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.ToolName).HasMaxLength(100).IsRequired();
        builder.Property(t => t.AgentName).HasMaxLength(100);
        builder.Property(t => t.ToolUseId).HasMaxLength(100);
        builder.Property(t => t.InputJson).HasColumnType("jsonb");
        builder.Property(t => t.OutputJson).HasColumnType("jsonb");
        builder.Property(t => t.FailureReason);

        builder.Property(t => t.Status)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(t => t.CreatedAt).IsRequired();

        // agent_run_id and agent_execution_id are indexed correlation columns, not
        // foreign keys. A tool runs during an agent turn, before that turn's row is
        // written, and the playground can call a tool outside any run. A hard key would
        // reject those writes — and since a failed audit write must not break the
        // user's request, the record would be silently lost.
        builder.HasIndex(t => t.AgentExecutionId);
        builder.HasIndex(t => t.AgentRunId);
        builder.HasIndex(t => new { t.OrganizationId, t.CreatedAt });
        builder.HasIndex(t => new { t.OrganizationId, t.ToolName });

        builder.BelongsToOrganization(t => t.OrganizationId);
    }
}
