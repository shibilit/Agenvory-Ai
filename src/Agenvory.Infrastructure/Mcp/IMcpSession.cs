namespace Agenvory.Infrastructure.Mcp;

/// <summary>
/// A live connection to one MCP server, narrowed to what this application needs.
/// </summary>
/// <remarks>
/// The seam exists so the tool wrapper and the catalogue can be tested without starting
/// a real server process, and so the MCP SDK's types stop here rather than spreading
/// through Infrastructure.
/// </remarks>
public interface IMcpSession : IAsyncDisposable
{
    string ServerName { get; }

    Task<IReadOnlyList<McpToolDescriptor>> ListToolsAsync(CancellationToken cancellationToken);

    Task<McpCallResult> CallToolAsync(
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken);
}

/// <summary>A tool as one MCP server describes it.</summary>
/// <param name="InputSchema">
/// JSON Schema, as the server published it. It is remote input: the catalogue checks it
/// parses before registering the tool, because a schema we cannot read would make every
/// call to that tool fail validation.
/// </param>
public sealed record McpToolDescriptor(
    string Name,
    string? Description,
    string InputSchema
);

/// <param name="IsError">
/// Reported by the server. A tool that failed is not a transport failure, so it comes
/// back as a result and the model is told.
/// </param>
public sealed record McpCallResult(string Json, bool IsError);
