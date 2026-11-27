using Agenvory.Application.Tools;
using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.Mcp;

/// <summary>
/// An agent's declared tools, plus the MCP tools configuration grants it.
/// </summary>
/// <remarks>
/// Grants are resolved against the catalogue's live tool list rather than guessed from
/// configuration, so an agent is only ever granted a tool that actually exists. A
/// server listed in configuration but unreachable grants nothing, which is the
/// difference between an agent being offered a tool and an agent being offered a tool
/// that fails on every call.
/// </remarks>
public sealed class ConfiguredAgentToolPolicy : IAgentToolPolicy
{
    private readonly McpOptions _options;
    private readonly McpToolCatalog _catalog;

    public ConfiguredAgentToolPolicy(IOptions<McpOptions> options, McpToolCatalog catalog)
    {
        _options = options.Value;
        _catalog = catalog;
    }

    public IReadOnlyList<string> Resolve(string agentName, IReadOnlyList<string> declaredTools)
    {
        ArgumentNullException.ThrowIfNull(declaredTools);

        if (!_options.Enabled || string.IsNullOrWhiteSpace(agentName))
        {
            return declaredTools;
        }

        var granted = _options.Servers
            .Where(server => server.Enabled
                             && server.GrantTo.Contains(agentName, StringComparer.OrdinalIgnoreCase))
            .Select(server => server.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (granted.Count == 0)
        {
            return declaredTools;
        }

        var effective = new List<string>(declaredTools);
        var seen = new HashSet<string>(declaredTools, StringComparer.OrdinalIgnoreCase);

        foreach (var tool in _catalog.GetTools().OfType<McpTool>())
        {
            if (granted.Contains(tool.ServerName) && seen.Add(tool.Name))
            {
                effective.Add(tool.Name);
            }
        }

        return effective;
    }
}
