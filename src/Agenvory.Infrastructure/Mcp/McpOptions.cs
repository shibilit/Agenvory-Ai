using System.ComponentModel.DataAnnotations;

namespace Agenvory.Infrastructure.Mcp;

/// <summary>
/// Which MCP servers to connect to. Bound from the <c>Mcp</c> configuration section.
/// </summary>
/// <remarks>
/// Off by default, and deliberately so. Every connected server adds tools the model can
/// see, and each one is a process or an endpoint outside this application. Connect one,
/// confirm it behaves, then add the next.
/// </remarks>
public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    public bool Enabled { get; set; }

    /// <summary>
    /// How long to wait for a server to start and complete the MCP handshake. A server
    /// that misses this is skipped, not retried forever — one broken entry must not
    /// stop the application booting.
    /// </summary>
    [Range(1, 300)]
    public int ConnectTimeoutSeconds { get; set; } = 30;

    public IList<McpServerOptions> Servers { get; set; } = [];
}

/// <summary>
/// One MCP server. Exactly one of <see cref="Command"/> and <see cref="Url"/> must be
/// set: a command is launched as a child process over stdio, a URL is reached over HTTP.
/// </summary>
public sealed class McpServerOptions
{
    /// <summary>
    /// Short identifier, used to namespace this server's tools as
    /// <c>mcp__{name}__{tool}</c>. Keep it to letters, digits and underscores.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    /// <summary>Executable to launch for a stdio server, for example <c>npx</c>.</summary>
    public string? Command { get; set; }

    public IList<string> Arguments { get; set; } = [];

    public string? WorkingDirectory { get; set; }

    /// <summary>
    /// Extra environment variables for a stdio server. Put secrets in the application's
    /// own configuration and reference them here; never commit a value.
    /// </summary>
    public IDictionary<string, string> EnvironmentVariables { get; set; } =
        new Dictionary<string, string>();

    /// <summary>Endpoint for an HTTP server.</summary>
    public string? Url { get; set; }

    /// <summary>
    /// Which of the server's tools to expose. Empty means all of them.
    /// </summary>
    /// <remarks>
    /// Exposing everything a server advertises is safe on its own, because exposure is
    /// not permission: no agent can call a tool that <see cref="GrantTo"/> has not
    /// granted it. Use this when a server offers more than you want in the catalogue at
    /// all — a write tool on a server you only want to read from, say.
    /// </remarks>
    public IList<string> AllowedTools { get; set; } = [];

    /// <summary>
    /// Agents allowed to call this server's tools, by name.
    /// </summary>
    /// <remarks>
    /// Empty grants nothing, which is the safe default: a newly connected server is
    /// visible in the catalogue but unreachable until someone names an agent here.
    /// Built-in agents declare their tools in code and cannot know about a server that
    /// exists only in this deployment's configuration, so this is where the two meet.
    /// </remarks>
    public IList<string> GrantTo { get; set; } = [];

    /// <summary>True when this entry describes a stdio server.</summary>
    public bool IsStdio => !string.IsNullOrWhiteSpace(Command);

    /// <summary>True when this entry describes an HTTP server.</summary>
    public bool IsHttp => !string.IsNullOrWhiteSpace(Url);

    /// <summary>
    /// Returns null when the entry is usable, or the reason it is not.
    /// </summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "An MCP server entry has no name.";
        }

        return (IsStdio, IsHttp) switch
        {
            (false, false) => $"MCP server '{Name}' sets neither Command nor Url.",
            (true, true) => $"MCP server '{Name}' sets both Command and Url; pick one.",
            _ => null,
        };
    }
}
