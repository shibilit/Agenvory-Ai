using Agenvory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Agenvory.Infrastructure.Persistence.Configurations;

public sealed class AgentConfiguration : IEntityTypeConfiguration<Agent>
{
    public void Configure(EntityTypeBuilder<Agent> builder)
    {
        builder.ToTable("agents");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.Name).HasMaxLength(100).IsRequired();
        builder.Property(a => a.Role).HasMaxLength(100).IsRequired();
        builder.Property(a => a.Description);
        builder.Property(a => a.SystemPrompt).IsRequired();
        builder.Property(a => a.Model).HasMaxLength(150);
        builder.Property(a => a.CreatedAt).IsRequired();

        // Unique per tenant rather than globally: two organizations may both configure
        // an agent called "researcher" without colliding.
        builder.HasIndex(a => new { a.OrganizationId, a.Name }).IsUnique();

        builder.MayBelongToOrganization(a => a.OrganizationId);
    }
}

public sealed class ToolConfiguration : IEntityTypeConfiguration<Tool>
{
    public void Configure(EntityTypeBuilder<Tool> builder)
    {
        builder.ToTable("tools");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.Name).HasMaxLength(100).IsRequired();
        builder.Property(t => t.Description);

        // JSON Schema for the tool input. Every call is validated against it.
        builder.Property(t => t.InputSchema).HasColumnType("jsonb").IsRequired();

        builder.Property(t => t.CreatedAt).IsRequired();

        builder.HasIndex(t => t.Name).IsUnique();
    }
}

public sealed class AgentToolConfiguration : IEntityTypeConfiguration<AgentTool>
{
    public void Configure(EntityTypeBuilder<AgentTool> builder)
    {
        builder.ToTable("agent_tools");

        builder.HasKey(at => new { at.AgentId, at.ToolId });

        builder.Property(at => at.CreatedAt).IsRequired();

        builder.HasOne(at => at.Agent)
            .WithMany(a => a.AgentTools)
            .HasForeignKey(at => at.AgentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(at => at.Tool)
            .WithMany(t => t.AgentTools)
            .HasForeignKey(at => at.ToolId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(at => at.ToolId);
    }
}
