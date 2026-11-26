namespace Agenvory.Application.Tools;

/// <inheritdoc cref="IToolRegistry"/>
public sealed class ToolRegistry : IToolRegistry
{
    private readonly Dictionary<string, ITool> _tools;

    public ToolRegistry(IEnumerable<ITool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        _tools = new Dictionary<string, ITool>(StringComparer.OrdinalIgnoreCase);

        foreach (var tool in tools)
        {
            // Two tools answering to one name would make permission lists ambiguous:
            // granting "file_read" would grant whichever one DI happened to order first.
            if (!_tools.TryAdd(tool.Name, tool))
            {
                throw new InvalidOperationException(
                    $"Two tools are registered under the name '{tool.Name}'. " +
                    "Tool names must be unique.");
            }
        }

        Definitions = _tools.Values
            .Select(t => new ToolDefinition(t.Name, t.Description, t.InputSchema, t.RequiresApproval))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<ToolDefinition> Definitions { get; }

    public bool TryGet(string name, out ITool? tool)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            tool = null;
            return false;
        }

        return _tools.TryGetValue(name.Trim(), out tool);
    }

    public bool Contains(string name) => TryGet(name, out _);

    public IReadOnlyList<ToolDefinition> ResolveAll(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        var resolved = new List<ToolDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            if (!seen.Add(name) || !TryGet(name, out var tool) || tool is null)
            {
                continue;
            }

            resolved.Add(new ToolDefinition(
                tool.Name, tool.Description, tool.InputSchema, tool.RequiresApproval));
        }

        return resolved;
    }
}
