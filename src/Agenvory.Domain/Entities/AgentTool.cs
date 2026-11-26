namespace Agenvory.Domain.Entities;

/// <summary>
/// Grants one agent permission to call one tool. The absence of a row is a denial —
/// permission is never implied.
/// </summary>
public class AgentTool
{
    public Guid AgentId { get; set; }

    public Agent? Agent { get; set; }

    public Guid ToolId { get; set; }

    public Tool? Tool { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
