namespace Agenvory.Domain.Entities;

/// <summary>
/// A configured AI agent: its role, system prompt, model and activation state.
/// </summary>
/// <remarks>
/// The seven built-in agents are defined in code, not here. This table is for agents an
/// organization configures itself. <see cref="OrganizationId"/> is null for a global
/// agent and set for a tenant's own.
/// </remarks>
public class Agent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Null for a platform-wide agent; set for one an organization created.</summary>
    public Guid? OrganizationId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string SystemPrompt { get; set; } = string.Empty;

    /// <summary>Null uses the configured default model.</summary>
    public string? Model { get; set; }

    public int? MaxTokens { get; set; }

    public int TimeoutSeconds { get; set; } = 300;

    public bool RequiresApproval { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? UpdatedAt { get; set; }

    public ICollection<AgentTool> AgentTools { get; set; } = new List<AgentTool>();
}
