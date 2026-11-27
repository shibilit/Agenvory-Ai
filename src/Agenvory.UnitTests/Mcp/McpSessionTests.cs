using System.ComponentModel;
using System.IO.Pipelines;
using System.Text.Json;
using Agenvory.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

// Both this project's MCP options and the SDK's server options are called
// McpServerOptions. The alias keeps the unqualified name meaning ours.
using SdkServerOptions = ModelContextProtocol.Server.McpServerOptions;

namespace Agenvory.UnitTests.Mcp;

/// <summary>
/// <see cref="McpSession"/> against a real MCP server, spoken to over the real protocol.
/// </summary>
/// <remarks>
/// Both sides run in this process, joined by a pair of pipes — no child process, no
/// package downloaded from a registry, nothing to reach the network. That matters for
/// two reasons: the test is deterministic and safe to run anywhere, and it is the only
/// thing that checks this adapter's translation of the SDK's shapes. Everything else in
/// the MCP layer is tested through <c>IMcpSession</c>, so a mistake here would
/// otherwise go unseen until a real server was connected.
/// </remarks>
public class McpSessionTests : IAsyncLifetime
{
    private McpServer? _server;
    private McpSession? _session;
    private CancellationTokenSource? _serverLifetime;

    [McpServerToolType]
    private static class TestTools
    {
        [McpServerTool(Name = "read_note")]
        [Description("Reads a note by name.")]
        public static string ReadNote(
            [Description("The note to read.")] string name) =>
            name == "missing" ? throw new InvalidOperationException("no such note") : $"contents of {name}";

        [McpServerTool(Name = "add")]
        [Description("Adds two numbers.")]
        public static int Add(int a, int b) => a + b;
    }

    public async Task InitializeAsync()
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();

        var serverTransport = new StreamServerTransport(
            clientToServer.Reader.AsStream(),
            serverToClient.Writer.AsStream(),
            "agenvory-test-server");

        var options = new SdkServerOptions
        {
            ServerInfo = new Implementation { Name = "agenvory-test-server", Version = "1.0.0" },
            ToolCollection =
            [
                McpServerTool.Create(TestTools.ReadNote),
                McpServerTool.Create(TestTools.Add),
            ],
        };

        _server = McpServer.Create(
            serverTransport, options, NullLoggerFactory.Instance, serviceProvider: null);

        _serverLifetime = new CancellationTokenSource();
        _ = _server.RunAsync(_serverLifetime.Token);

        var clientTransport = new StreamClientTransport(
            clientToServer.Writer.AsStream(),
            serverToClient.Reader.AsStream());

        _session = await McpSession.ConnectAsync(
            "testsrv",
            clientTransport,
            NullLoggerFactory.Instance,
            NullLogger<McpSession>.Instance,
            default);
    }

    public async Task DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }

        if (_serverLifetime is not null)
        {
            await _serverLifetime.CancelAsync();
            _serverLifetime.Dispose();
        }

        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public void ConnectAsync_ReportsTheServerNameWeGaveIt()
    {
        // Ours, not the server's: it is what namespaces the tools on this side.
        Assert.Equal("testsrv", _session!.ServerName);
    }

    [Fact]
    public async Task ListToolsAsync_ReturnsTheServersToolsWithUsableSchemas()
    {
        var tools = await _session!.ListToolsAsync(default);

        Assert.Equal(2, tools.Count);

        var readNote = tools.Single(tool => tool.Name == "read_note");
        Assert.Equal("Reads a note by name.", readNote.Description);

        // The schema arrives as JSON text, which is what the catalogue validates and
        // the executor later enforces.
        var schema = JsonDocument.Parse(readNote.InputSchema).RootElement;
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.True(schema.GetProperty("properties").TryGetProperty("name", out _));
    }

    [Fact]
    public async Task CallToolAsync_SendsArgumentsAndReturnsTheResult()
    {
        var result = await _session!.CallToolAsync(
            "read_note", """{"name":"notes.txt"}""", default);

        Assert.False(result.IsError);
        Assert.Contains("contents of notes.txt", result.Json);
    }

    [Fact]
    public async Task CallToolAsync_SendsTypedArgumentsCorrectly()
    {
        // Numbers must not arrive as strings, or a typed server-side parameter fails to
        // bind — the kind of mistake that only shows up against a real server.
        var result = await _session!.CallToolAsync("add", """{"a":2,"b":3}""", default);

        Assert.False(result.IsError);
        Assert.Contains("5", result.Json);
    }

    [Fact]
    public async Task CallToolAsync_ReportsAServerSideFailureAsAnErrorResult()
    {
        var result = await _session!.CallToolAsync(
            "read_note", """{"name":"missing"}""", default);

        // A tool that threw on the server comes back as a result, not a transport
        // failure — which is what lets the run continue and the model try something
        // else. Note what is NOT asserted: the exception message. An MCP server does
        // not have to disclose it, and this one does not, so the only thing we can rely
        // on is the error flag and whatever text the server chose to send.
        Assert.True(result.IsError);
        Assert.Contains("error", result.Json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("read_note", result.Json);
    }

    [Fact]
    public async Task CallToolAsync_HandlesAToolWithNoArguments()
    {
        var result = await _session!.CallToolAsync("add", "{}", default);

        // Missing required arguments are the server's business to report; what matters
        // here is that an empty object is sent as an empty object.
        Assert.NotNull(result.Json);
    }

    [Fact]
    public async Task TheWholeLayerWorksEndToEnd_FromCatalogueToToolCall()
    {
        // The catalogue, the namespacing and the wrapper, over a real session.
        var catalog = new McpToolCatalog(
            Microsoft.Extensions.Options.Options.Create(new McpOptions
            {
                Enabled = true,
                Servers =
                [
                    new Agenvory.Infrastructure.Mcp.McpServerOptions
                    {
                        Name = "testsrv",
                        // Never launched: the connect delegate below hands back the
                        // session that is already talking to the in-process server.
                        Command = "unused",
                    },
                ],
            }),
            NullLoggerFactory.Instance,
            NullLogger<McpToolCatalog>.Instance,
            (_, _) => Task.FromResult<IMcpSession>(_session!));

        await catalog.InitializeAsync(default);

        var tool = catalog.GetTools().Single(t => t.Name == "mcp__testsrv__read_note");

        var output = await tool.ExecuteAsync(
            new Agenvory.Application.Tools.ToolInput("""{"name":"notes.txt"}"""), default);

        Assert.False(output.IsError);
        Assert.Contains("contents of notes.txt", output.Json);
    }
}
