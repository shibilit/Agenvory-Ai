using System.Text;
using System.Text.Json;
using Agenvory.Application.Tools;
using Json.Schema;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.Mcp;

/// <summary>
/// Connects the configured MCP servers and presents their tools to the registry.
/// </summary>
/// <remarks>
/// Connection happens once at startup. One unreachable server is skipped with a logged
/// reason and the rest still connect — a broken entry in configuration must not stop
/// the application booting, and the catalogue reports what is connected so the problem
/// is visible rather than silent.
/// </remarks>
public sealed class McpToolCatalog : IToolSource, IAsyncDisposable
{
    private readonly McpOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<McpToolCatalog> _logger;
    private readonly Func<McpServerOptions, CancellationToken, Task<IMcpSession>> _connect;

    private readonly List<IMcpSession> _sessions = [];
    private readonly List<McpServerStatus> _statuses = [];

    private volatile IReadOnlyList<ITool> _tools = [];
    private int _revision;

    public McpToolCatalog(
        IOptions<McpOptions> options,
        ILoggerFactory loggerFactory,
        ILogger<McpToolCatalog> logger,
        Func<McpServerOptions, CancellationToken, Task<IMcpSession>>? connect = null)
    {
        _options = options.Value;
        _loggerFactory = loggerFactory;
        _logger = logger;

        // Overridable so the catalogue can be tested without starting a server process.
        _connect = connect ?? DefaultConnectAsync;
    }

    public int Revision => _revision;

    public IReadOnlyList<ITool> GetTools() => _tools;

    /// <summary>What happened to each configured server, for the status endpoint.</summary>
    public IReadOnlyList<McpServerStatus> Statuses
    {
        get
        {
            lock (_statuses)
            {
                return _statuses.ToList();
            }
        }
    }

    /// <summary>
    /// Connects every enabled server and builds the tool list. Safe to call when MCP is
    /// disabled; it does nothing.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("MCP is disabled; no servers will be connected.");
            return;
        }

        var tools = new List<ITool>();
        var statuses = new List<McpServerStatus>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var server in _options.Servers)
        {
            if (!server.Enabled)
            {
                statuses.Add(McpServerStatus.Skipped(server.Name, "Disabled in configuration."));
                continue;
            }

            if (server.Validate() is { } invalid)
            {
                _logger.LogError("Skipping an MCP server: {Reason}", invalid);
                statuses.Add(McpServerStatus.Failed(server.Name, invalid));
                continue;
            }

            if (!usedNames.Add(server.Name))
            {
                var reason = $"Another server is already configured as '{server.Name}'.";
                _logger.LogError("Skipping a duplicate MCP server name. {Reason}", reason);
                statuses.Add(McpServerStatus.Failed(server.Name, reason));
                continue;
            }

            statuses.Add(await ConnectServerAsync(server, tools, cancellationToken));
        }

        _tools = tools;

        lock (_statuses)
        {
            _statuses.Clear();
            _statuses.AddRange(statuses);
        }

        // Moved last, so the registry only ever sees a complete tool list.
        Interlocked.Increment(ref _revision);

        _logger.LogInformation(
            "MCP ready: {ToolCount} tools from {ConnectedCount} of {ConfiguredCount} servers.",
            tools.Count,
            statuses.Count(status => status.Connected),
            _options.Servers.Count);
    }

    private async Task<McpServerStatus> ConnectServerAsync(
        McpServerOptions server,
        List<ITool> tools,
        CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(_options.ConnectTimeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeout.Token);

        try
        {
            var session = await _connect(server, linked.Token);
            _sessions.Add(session);

            var descriptors = await session.ListToolsAsync(linked.Token);
            var accepted = new List<string>();

            foreach (var descriptor in descriptors)
            {
                if (server.AllowedTools.Count > 0
                    && !server.AllowedTools.Contains(descriptor.Name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                // A schema we cannot read would make every call to this tool fail
                // validation, so the tool is left out rather than registered broken.
                if (!IsUsableSchema(descriptor.InputSchema, out var schemaProblem))
                {
                    _logger.LogWarning(
                        "Skipping MCP tool {ServerName}/{ToolName}: {Problem}",
                        server.Name, descriptor.Name, schemaProblem);
                    continue;
                }

                var name = BuildToolName(server.Name, descriptor.Name);

                tools.Add(new McpTool(
                    session,
                    descriptor.Name,
                    name,
                    BuildDescription(server.Name, descriptor),
                    descriptor.InputSchema));

                accepted.Add(name);
            }

            _logger.LogInformation(
                "Connected MCP server {ServerName} with {ToolCount} usable tools.",
                server.Name, accepted.Count);

            return McpServerStatus.Ok(server.Name, accepted, server.GrantTo.ToList());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            var reason = $"Did not connect within {_options.ConnectTimeoutSeconds}s.";
            _logger.LogError("MCP server {ServerName} timed out. {Reason}", server.Name, reason);
            return McpServerStatus.Failed(server.Name, reason);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex, "MCP server {ServerName} could not be connected.", server.Name);

            return McpServerStatus.Failed(server.Name, ex.Message);
        }
    }

    private Task<IMcpSession> DefaultConnectAsync(
        McpServerOptions server,
        CancellationToken cancellationToken) =>
        McpSession
            .ConnectAsync(server, _loggerFactory, _logger, cancellationToken)
            .ContinueWith(
                task => (IMcpSession)task.GetAwaiter().GetResult(),
                cancellationToken,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

    /// <summary>
    /// Namespaces a remote tool as <c>mcp__{server}__{tool}</c>.
    /// </summary>
    /// <remarks>
    /// Two jobs. It stops a server registering a name that shadows a built-in tool —
    /// an MCP server offering its own "file_read" cannot displace ours, because ours
    /// never carries the prefix. And it keeps the name inside what the Messages API
    /// accepts for a tool name, so an awkward remote name does not fail the request.
    /// </remarks>
    public static string BuildToolName(string serverName, string toolName)
    {
        var name = $"{ToolRegistry.RemoteToolPrefix}{Sanitize(serverName)}__{Sanitize(toolName)}";

        return name.Length <= 128 ? name : name[..128];
    }

    private static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var character in value)
        {
            builder.Append(
                char.IsAsciiLetterOrDigit(character) || character is '_' or '-'
                    ? character
                    : '_');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Says where a tool came from, in the text the model reads.
    /// </summary>
    /// <remarks>
    /// The description is written by the remote server, so it is untrusted text going
    /// straight into the model's context. Naming the server is not a defence against
    /// that — it is so the model, and anyone reading a transcript, can tell a remote
    /// capability from a built-in one.
    /// </remarks>
    private static string BuildDescription(string serverName, McpToolDescriptor descriptor)
    {
        var description = string.IsNullOrWhiteSpace(descriptor.Description)
            ? "No description was provided by the server."
            : descriptor.Description.Trim();

        return $"[via the '{serverName}' MCP server] {description}";
    }

    private static bool IsUsableSchema(string schemaJson, out string? problem)
    {
        try
        {
            using var document = JsonDocument.Parse(schemaJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                problem = "its input schema is not a JSON object";
                return false;
            }

            JsonSchema.FromText(schemaJson);

            problem = null;
            return true;
        }
        catch (JsonException ex)
        {
            problem = $"its input schema could not be read ({ex.Message})";
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions)
        {
            try
            {
                await session.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex, "Failed to close the MCP session for {ServerName}.", session.ServerName);
            }
        }

        _sessions.Clear();
    }
}

/// <summary>What happened to one configured MCP server.</summary>
public sealed record McpServerStatus(
    string Name,
    bool Connected,
    IReadOnlyList<string> Tools,
    IReadOnlyList<string> GrantedTo,
    string? Problem
)
{
    public static McpServerStatus Ok(
        string name, IReadOnlyList<string> tools, IReadOnlyList<string> grantedTo) =>
        new(name, true, tools, grantedTo, null);

    public static McpServerStatus Failed(string name, string problem) =>
        new(name, false, [], [], problem);

    public static McpServerStatus Skipped(string name, string reason) =>
        new(name, false, [], [], reason);
}
