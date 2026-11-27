using Agenvory.Application.Tools;

namespace Agenvory.Infrastructure.Mcp;

/// <summary>
/// One MCP server tool, presented as an ordinary <see cref="ITool"/>.
/// </summary>
/// <remarks>
/// The whole point of M7 is this type being unremarkable. An MCP tool goes through the
/// same <see cref="IToolExecutor"/> gate as a built-in one — the same permission check,
/// the same schema validation, the same audit row — because it is the same interface.
/// Nothing above Infrastructure can tell the difference, and nothing has to.
/// </remarks>
public sealed class McpTool : ITool
{
    private readonly IMcpSession _session;
    private readonly string _remoteName;

    public McpTool(
        IMcpSession session,
        string remoteName,
        string name,
        string description,
        string inputSchema)
    {
        _session = session;
        _remoteName = remoteName;

        Name = name;
        Description = description;
        InputSchema = inputSchema;
    }

    /// <summary>The namespaced name agents and the model see.</summary>
    public string Name { get; }

    public string Description { get; }

    public string InputSchema { get; }

    /// <summary>
    /// Always false for an MCP tool.
    /// </summary>
    /// <remarks>
    /// A remote server declaring its own tool harmless would be the server grading its
    /// own homework, so the flag is not taken from it. Control over what a server may do
    /// lives in configuration — which servers are connected, and which agents are
    /// granted their tools.
    /// </remarks>
    public bool RequiresApproval => false;

    /// <summary>Which server this tool came from.</summary>
    public string ServerName => _session.ServerName;

    /// <summary>The tool's name on the server, before namespacing.</summary>
    public string RemoteName => _remoteName;

    public async Task<ToolOutput> ExecuteAsync(ToolInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        try
        {
            // The remote name, not ours: the namespace prefix exists for this side only.
            var result = await _session.CallToolAsync(_remoteName, input.Json, cancellationToken);

            return result.IsError
                ? new ToolOutput(result.Json, IsError: true,
                    FailureReason: $"The '{ServerName}' MCP server reported an error.")
                : ToolOutput.Success(result.Json);
        }
        catch (OperationCanceledException)
        {
            // The executor's deadline or the caller's cancellation; both belong to it.
            throw;
        }
        catch (Exception ex)
        {
            // A server that has died, a broken pipe, a protocol error. The run carries
            // on and the model is told, rather than one unreachable server failing
            // everything.
            return ToolOutput.Failure(
                $"The '{ServerName}' MCP server could not be reached: {ex.Message}");
        }
    }
}
