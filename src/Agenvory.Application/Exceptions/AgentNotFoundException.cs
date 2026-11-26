namespace Agenvory.Application.Exceptions;

/// <summary>
/// No agent is registered under the requested name.
/// </summary>
public sealed class AgentNotFoundException : Exception
{
    public AgentNotFoundException(string requestedName, IEnumerable<string> knownNames)
        : base($"No agent named '{requestedName}'. Known agents: {string.Join(", ", knownNames)}.")
    {
        RequestedName = requestedName;
    }

    public string RequestedName { get; }
}
