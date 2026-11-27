using Agenvory.Infrastructure.Mcp;

namespace Agenvory.UnitTests.Mcp;

/// <summary>
/// Stands in for a connected MCP server, so the wrapper and the catalogue can be tested
/// without starting a process.
/// </summary>
public sealed class FakeMcpSession : IMcpSession
{
    public FakeMcpSession(string serverName = "files") => ServerName = serverName;

    public string ServerName { get; }

    public List<McpToolDescriptor> Tools { get; } =
    [
        new("read_file", "Read a file from the server.", """
            {
              "type": "object",
              "properties": { "path": { "type": "string" } },
              "required": ["path"],
              "additionalProperties": false
            }
            """),
    ];

    public List<(string Tool, string Arguments)> Calls { get; } = [];

    public Func<string, string, McpCallResult>? Behaviour { get; set; }

    public Exception? ThrowOnList { get; set; }

    public Exception? ThrowOnCall { get; set; }

    public bool Disposed { get; private set; }

    public Task<IReadOnlyList<McpToolDescriptor>> ListToolsAsync(CancellationToken cancellationToken)
    {
        if (ThrowOnList is not null)
        {
            throw ThrowOnList;
        }

        return Task.FromResult<IReadOnlyList<McpToolDescriptor>>(Tools);
    }

    public Task<McpCallResult> CallToolAsync(
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        Calls.Add((toolName, argumentsJson));

        if (ThrowOnCall is not null)
        {
            throw ThrowOnCall;
        }

        return Task.FromResult(
            Behaviour?.Invoke(toolName, argumentsJson)
            ?? new McpCallResult("""{"content":"file contents"}""", false));
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
