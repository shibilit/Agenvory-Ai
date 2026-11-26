namespace Agenvory.Application.Interfaces;

/// <summary>
/// Resolves agents by the name used in task plans and API routes.
/// </summary>
/// <remarks>
/// The orchestrator validates a plan's agent names against this registry before
/// executing anything, so a plan naming an agent that does not exist is rejected
/// rather than discovered half way through a run.
/// </remarks>
public interface IAgentRegistry
{
    /// <summary>Every registered agent's definition, in pipeline order.</summary>
    IReadOnlyList<AgentDefinition> Definitions { get; }

    /// <summary>
    /// The agent with this name, matched case-insensitively.
    /// </summary>
    /// <exception cref="Exceptions.AgentNotFoundException">No agent has that name.</exception>
    IAgent Get(string name);

    bool TryGet(string name, out IAgent? agent);

    bool Contains(string name);
}
