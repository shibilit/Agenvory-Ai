namespace Agenvory.Application.Tools;

/// <inheritdoc cref="IToolRegistry"/>
/// <remarks>
/// Built-in tools are fixed at startup; tools from an <see cref="IToolSource"/> arrive
/// later, when a connection is made. The lookup is therefore recomputed whenever the
/// sources' combined revision moves, rather than built once in the constructor.
/// </remarks>
public sealed class ToolRegistry : IToolRegistry
{
    /// <summary>
    /// Prefix reserved for tools reached through MCP. A built-in tool never starts with
    /// it, so a remote server cannot register a name that shadows one of ours.
    /// </summary>
    public const string RemoteToolPrefix = "mcp__";

    private readonly IReadOnlyList<ITool> _builtIn;
    private readonly IReadOnlyList<IToolSource> _sources;

    private volatile Snapshot _snapshot;

    public ToolRegistry(IEnumerable<ITool> tools, IEnumerable<IToolSource>? sources = null)
    {
        ArgumentNullException.ThrowIfNull(tools);

        _builtIn = tools.ToList();
        _sources = sources?.ToList() ?? [];

        foreach (var tool in _builtIn)
        {
            if (tool.Name.StartsWith(RemoteToolPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Built-in tool '{tool.Name}' uses the '{RemoteToolPrefix}' prefix, " +
                    "which is reserved for tools reached through MCP.");
            }
        }

        _snapshot = Build(_builtIn, [], revision: -1);
    }

    public IReadOnlyList<ToolDefinition> Definitions => Current.Definitions;

    public bool TryGet(string name, out ITool? tool)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            tool = null;
            return false;
        }

        return Current.Tools.TryGetValue(name.Trim(), out tool);
    }

    public bool Contains(string name) => TryGet(name, out _);

    public IReadOnlyList<ToolDefinition> ResolveAll(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        var snapshot = Current;
        var resolved = new List<ToolDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)
                || !seen.Add(name)
                || !snapshot.Tools.TryGetValue(name.Trim(), out var tool))
            {
                continue;
            }

            resolved.Add(Describe(tool));
        }

        return resolved;
    }

    private Snapshot Current
    {
        get
        {
            var revision = 0;

            foreach (var source in _sources)
            {
                revision += source.Revision;
            }

            var current = _snapshot;

            if (current.Revision == revision)
            {
                return current;
            }

            var discovered = _sources.SelectMany(source => source.GetTools()).ToList();

            return _snapshot = Build(_builtIn, discovered, revision);
        }
    }

    private static Snapshot Build(
        IReadOnlyList<ITool> builtIn,
        IReadOnlyList<ITool> discovered,
        int revision)
    {
        var tools = new Dictionary<string, ITool>(StringComparer.OrdinalIgnoreCase);

        foreach (var tool in builtIn)
        {
            // Two tools answering to one name would make permission lists ambiguous:
            // granting "file_read" would grant whichever one DI happened to order first.
            if (!tools.TryAdd(tool.Name, tool))
            {
                throw new InvalidOperationException(
                    $"Two tools are registered under the name '{tool.Name}'. " +
                    "Tool names must be unique.");
            }
        }

        // A discovered tool never displaces a built-in one. Names are namespaced on the
        // way in, so a clash here means two servers produced the same namespaced name;
        // the first wins and the duplicate is dropped rather than silently taking over.
        foreach (var tool in discovered)
        {
            tools.TryAdd(tool.Name, tool);
        }

        var definitions = tools.Values
            .Select(Describe)
            .OrderBy(definition => definition.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new Snapshot(revision, tools, definitions);
    }

    private static ToolDefinition Describe(ITool tool) =>
        new(tool.Name, tool.Description, tool.InputSchema, tool.RequiresApproval);

    private sealed record Snapshot(
        int Revision,
        Dictionary<string, ITool> Tools,
        IReadOnlyList<ToolDefinition> Definitions
    );
}
