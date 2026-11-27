namespace Agenvory.Application.Tools;

/// <summary>
/// Decides an agent's effective tool permissions.
/// </summary>
/// <remarks>
/// The built-in agents declare their tools in code, which is right for the tools that
/// ship with them. Tools reached through MCP are deployment-specific — which servers
/// are connected is a configuration decision — so they cannot be hardcoded into an
/// agent definition. This is the seam where the two are combined.
/// </remarks>
public interface IAgentToolPolicy
{
    /// <summary>
    /// The tools this agent may call: the ones it declares, plus anything granted to it
    /// by configuration.
    /// </summary>
    IReadOnlyList<string> Resolve(string agentName, IReadOnlyList<string> declaredTools);
}

/// <summary>
/// Grants nothing beyond what an agent declares. Used where no MCP configuration
/// exists, and in tests.
/// </summary>
public sealed class DeclaredToolsOnlyPolicy : IAgentToolPolicy
{
    public IReadOnlyList<string> Resolve(string agentName, IReadOnlyList<string> declaredTools) =>
        declaredTools;
}
