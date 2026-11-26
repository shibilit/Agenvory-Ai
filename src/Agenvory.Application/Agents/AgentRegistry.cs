using Agenvory.Application.Exceptions;
using Agenvory.Application.Interfaces;

namespace Agenvory.Application.Agents;

/// <inheritdoc cref="IAgentRegistry"/>
public sealed class AgentRegistry : IAgentRegistry
{
    private readonly Dictionary<string, IAgent> _agents;

    public AgentRegistry(IEnumerable<IAgent> agents)
    {
        ArgumentNullException.ThrowIfNull(agents);

        _agents = new Dictionary<string, IAgent>(StringComparer.OrdinalIgnoreCase);

        foreach (var agent in agents)
        {
            // Two agents answering to one name would make task plans ambiguous, and
            // which one ran would depend on registration order. Fail at startup.
            if (!_agents.TryAdd(agent.Name, agent))
            {
                throw new InvalidOperationException(
                    $"Two agents are registered under the name '{agent.Name}'. " +
                    "Agent names must be unique.");
            }
        }

        Definitions = _agents.Values
            .Select(a => a.Definition)
            .OrderBy(PipelinePosition)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<AgentDefinition> Definitions { get; }

    public IAgent Get(string name) =>
        TryGet(name, out var agent) && agent is not null
            ? agent
            : throw new AgentNotFoundException(name, _agents.Keys);

    public bool TryGet(string name, out IAgent? agent)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            agent = null;
            return false;
        }

        return _agents.TryGetValue(name.Trim(), out agent);
    }

    public bool Contains(string name) => TryGet(name, out _);

    /// <summary>
    /// Orders the listing the way a run flows — plan, research, analyse, write, review —
    /// rather than alphabetically. Agents outside the built-in set sort last.
    /// </summary>
    private static int PipelinePosition(AgentDefinition definition)
    {
        for (var position = 0; position < AgentNames.All.Count; position++)
        {
            if (string.Equals(
                    AgentNames.All[position], definition.Name, StringComparison.OrdinalIgnoreCase))
            {
                return position;
            }
        }

        return int.MaxValue;
    }
}
