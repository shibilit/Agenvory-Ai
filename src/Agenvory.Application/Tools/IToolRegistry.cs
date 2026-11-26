namespace Agenvory.Application.Tools;

/// <summary>
/// Resolves tools by the name agents and task plans use.
/// </summary>
public interface IToolRegistry
{
    /// <summary>Every registered tool's definition, ordered by name.</summary>
    IReadOnlyList<ToolDefinition> Definitions { get; }

    bool TryGet(string name, out ITool? tool);

    bool Contains(string name);

    /// <summary>
    /// The definitions for these names, skipping any that are not registered.
    /// </summary>
    /// <remarks>
    /// Skipping rather than throwing: an agent's permission list may name a tool that
    /// this deployment does not have — an MCP server that is not connected, say. The
    /// agent then simply is not offered it, which is the safe outcome. The executor
    /// still refuses a call to anything unregistered.
    /// </remarks>
    IReadOnlyList<ToolDefinition> ResolveAll(IEnumerable<string> names);
}

/// <summary>
/// What the model is told about a tool.
/// </summary>
public sealed record ToolDefinition(
    string Name,
    string Description,
    string InputSchema,
    bool RequiresApproval = false
);
