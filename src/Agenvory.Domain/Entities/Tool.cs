namespace Agenvory.Domain.Entities;

/// <summary>
/// A registered tool and its JSON Schema. Global, not tenant-owned: a tool is a
/// capability of the platform, and which agent may call it is decided by
/// <see cref="AgentTool"/>.
/// </summary>
public class Tool
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>
    /// JSON Schema for the tool's input, stored as JSONB. Every tool call is validated
    /// against this before execution.
    /// </summary>
    public string InputSchema { get; set; } = "{}";

    public bool IsActive { get; set; } = true;

    /// <summary>
    /// True when the tool can cause effects outside this system, so a call needs human
    /// approval and an audit entry.
    /// </summary>
    public bool RequiresApproval { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<AgentTool> AgentTools { get; set; } = new List<AgentTool>();
}
