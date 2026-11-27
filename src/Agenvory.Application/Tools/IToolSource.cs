namespace Agenvory.Application.Tools;

/// <summary>
/// Supplies tools that are not known at startup — an MCP server's tools, for instance,
/// which are discovered only once a connection is made.
/// </summary>
public interface IToolSource
{
    /// <summary>
    /// Changes whenever the set of tools changes. The registry rebuilds its lookup when
    /// this moves, so a source can connect, reconnect or drop out without anything
    /// having to notify the registry.
    /// </summary>
    int Revision { get; }

    IReadOnlyList<ITool> GetTools();
}
