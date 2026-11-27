using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Agenvory.Infrastructure.Mcp;

/// <summary>
/// <see cref="IMcpSession"/> over the official MCP C# SDK.
/// </summary>
public sealed class McpSession : IMcpSession
{
    private readonly McpClient _client;
    private readonly ILogger _logger;

    private McpSession(string serverName, McpClient client, ILogger logger)
    {
        ServerName = serverName;
        _client = client;
        _logger = logger;
    }

    public string ServerName { get; }

    /// <summary>
    /// Starts a server and completes the MCP handshake.
    /// </summary>
    public static async Task<McpSession> ConnectAsync(
        McpServerOptions options,
        ILoggerFactory loggerFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        IClientTransport transport = options.IsStdio
            ? new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = options.Name,
                Command = options.Command!,
                Arguments = options.Arguments.ToList(),
                WorkingDirectory = options.WorkingDirectory,
                EnvironmentVariables = options.EnvironmentVariables.Count == 0
                    ? null
                    : options.EnvironmentVariables.ToDictionary(
                        entry => entry.Key, entry => (string?)entry.Value),
            })
            : new HttpClientTransport(new HttpClientTransportOptions
            {
                Name = options.Name,
                Endpoint = new Uri(options.Url!),
            });

        return await ConnectAsync(options.Name, transport, loggerFactory, logger, cancellationToken);
    }

    /// <summary>
    /// Completes the handshake over a transport the caller supplies.
    /// </summary>
    /// <remarks>
    /// Both the stdio and HTTP paths end here, and so does the test that runs a real
    /// MCP server in-process over a pair of pipes. That test is the only coverage this
    /// adapter can have: everything above it is tested through
    /// <see cref="IMcpSession"/>, so a mistake in translating the SDK's shapes would
    /// otherwise reach production unexamined.
    /// </remarks>
    public static async Task<McpSession> ConnectAsync(
        string serverName,
        IClientTransport transport,
        ILoggerFactory loggerFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverName);
        ArgumentNullException.ThrowIfNull(transport);

        var client = await McpClient.CreateAsync(
            transport, clientOptions: null, loggerFactory, cancellationToken);

        return new McpSession(serverName, client, logger);
    }

    public async Task<IReadOnlyList<McpToolDescriptor>> ListToolsAsync(
        CancellationToken cancellationToken)
    {
        var tools = await _client.ListToolsAsync(cancellationToken: cancellationToken);

        return tools
            .Select(tool => new McpToolDescriptor(
                Name: tool.Name,
                Description: tool.Description,
                InputSchema: tool.JsonSchema.GetRawText()))
            .ToList();
    }

    public async Task<McpCallResult> CallToolAsync(
        string toolName,
        string argumentsJson,
        CancellationToken cancellationToken)
    {
        var arguments = ParseArguments(argumentsJson);

        var result = await _client.CallToolAsync(
            toolName, arguments, progress: null, options: null, cancellationToken);

        return new McpCallResult(Flatten(result), result.IsError ?? false);
    }

    /// <summary>
    /// Turns the validated input JSON into the loosely typed argument map the SDK takes.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> ParseArguments(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return new Dictionary<string, object?>();
        }

        using var document = JsonDocument.Parse(argumentsJson);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return new Dictionary<string, object?>();
        }

        var arguments = new Dictionary<string, object?>();

        foreach (var property in document.RootElement.EnumerateObject())
        {
            // Cloned: a JsonElement does not outlive the document it came from, and the
            // SDK serializes these after this method returns.
            arguments[property.Name] = property.Value.Clone();
        }

        return arguments;
    }

    /// <summary>
    /// Collapses the server's content blocks into one JSON payload for the model.
    /// </summary>
    /// <remarks>
    /// Structured content is preferred when the server provides it. Otherwise the text
    /// blocks are joined. Anything that is neither — an image, audio — is reported by
    /// kind rather than dropped silently, so the model is not left to infer that an
    /// empty result means nothing was returned.
    /// </remarks>
    private string Flatten(CallToolResult result)
    {
        if (result.StructuredContent is { } structured)
        {
            return structured.GetRawText();
        }

        var text = new List<string>();
        var otherKinds = new List<string>();

        foreach (var block in result.Content)
        {
            if (block is TextContentBlock textBlock)
            {
                text.Add(textBlock.Text);
            }
            else
            {
                otherKinds.Add(block.Type);
            }
        }

        if (otherKinds.Count > 0)
        {
            _logger.LogInformation(
                "MCP server {ServerName} returned {Kinds} content this application does " +
                "not forward.",
                ServerName, string.Join(", ", otherKinds.Distinct()));
        }

        return JsonSerializer.Serialize(new
        {
            content = string.Join("\n", text),
            unsupportedContent = otherKinds.Count == 0 ? null : otherKinds.Distinct().ToArray(),
        });
    }

    public async ValueTask DisposeAsync() => await _client.DisposeAsync();
}
