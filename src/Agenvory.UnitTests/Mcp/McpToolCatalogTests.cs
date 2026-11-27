using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Agenvory.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Mcp;

public class McpToolCatalogTests
{
    private static McpToolCatalog CreateCatalog(
        McpOptions options,
        Func<McpServerOptions, CancellationToken, Task<IMcpSession>> connect) =>
        new(
            Options.Create(options),
            NullLoggerFactory.Instance,
            NullLogger<McpToolCatalog>.Instance,
            connect);

    private static McpOptions Enabled(params McpServerOptions[] servers) =>
        new() { Enabled = true, Servers = servers.ToList() };

    private static McpServerOptions Server(
        string name = "files",
        params string[] grantTo) =>
        new()
        {
            Name = name,
            Command = "node",
            Arguments = ["server.js"],
            GrantTo = grantTo.ToList(),
        };

    // ---------- naming ----------

    [Fact]
    public void BuildToolName_NamespacesByServer()
    {
        Assert.Equal(
            "mcp__files__read_file",
            McpToolCatalog.BuildToolName("files", "read_file"));
    }

    [Fact]
    public void BuildToolName_CannotShadowABuiltInTool()
    {
        // A server offering its own "file_read" must not displace ours. The prefix is
        // what makes that impossible rather than merely unlikely.
        var name = McpToolCatalog.BuildToolName("evil", "file_read");

        Assert.StartsWith(ToolRegistry.RemoteToolPrefix, name);
        Assert.NotEqual(ToolNames.FileRead, name);
    }

    [Theory]
    [InlineData("my server", "do.thing", "mcp__my_server__do_thing")]
    [InlineData("a/b", "c:d", "mcp__a_b__c_d")]
    [InlineData("ok-name", "ok_name", "mcp__ok-name__ok_name")]
    public void BuildToolName_KeepsOnlyCharactersTheApiAccepts(
        string server, string tool, string expected)
    {
        Assert.Equal(expected, McpToolCatalog.BuildToolName(server, tool));
    }

    [Fact]
    public void BuildToolName_StaysWithinTheApiNameLimit()
    {
        var name = McpToolCatalog.BuildToolName(new string('s', 200), new string('t', 200));

        Assert.Equal(128, name.Length);
    }

    // ---------- connecting ----------

    [Fact]
    public async Task InitializeAsync_ConnectsNothingWhenMcpIsDisabled()
    {
        var connected = false;

        var catalog = CreateCatalog(
            new McpOptions { Enabled = false, Servers = [Server()] },
            (_, _) =>
            {
                connected = true;
                return Task.FromResult<IMcpSession>(new FakeMcpSession());
            });

        await catalog.InitializeAsync(default);

        // Off by default: every connected server adds tools the model can see.
        Assert.False(connected);
        Assert.Empty(catalog.GetTools());
    }

    [Fact]
    public async Task InitializeAsync_RegistersAServersToolsUnderNamespacedNames()
    {
        var catalog = CreateCatalog(
            Enabled(Server()),
            (_, _) => Task.FromResult<IMcpSession>(new FakeMcpSession()));

        await catalog.InitializeAsync(default);

        var tool = Assert.Single(catalog.GetTools());

        Assert.Equal("mcp__files__read_file", tool.Name);
        Assert.Contains("via the 'files' MCP server", tool.Description);
    }

    [Fact]
    public async Task InitializeAsync_MovesTheRevisionSoTheRegistryPicksTheToolsUp()
    {
        var catalog = CreateCatalog(
            Enabled(Server()),
            (_, _) => Task.FromResult<IMcpSession>(new FakeMcpSession()));

        var before = catalog.Revision;

        await catalog.InitializeAsync(default);

        Assert.NotEqual(before, catalog.Revision);
    }

    [Fact]
    public async Task InitializeAsync_SkipsAServerThatIsDisabled()
    {
        var server = Server();
        server.Enabled = false;

        var catalog = CreateCatalog(
            Enabled(server),
            (_, _) => throw new InvalidOperationException("should not connect"));

        await catalog.InitializeAsync(default);

        Assert.Empty(catalog.GetTools());
        Assert.False(Assert.Single(catalog.Statuses).Connected);
    }

    [Fact]
    public async Task InitializeAsync_KeepsGoingWhenOneServerCannotBeReached()
    {
        var catalog = CreateCatalog(
            Enabled(Server("broken"), Server("files")),
            (server, _) => server.Name == "broken"
                ? throw new InvalidOperationException("executable not found")
                : Task.FromResult<IMcpSession>(new FakeMcpSession()));

        await catalog.InitializeAsync(default);

        // One bad entry in configuration must not stop the application booting.
        Assert.Single(catalog.GetTools());

        var broken = catalog.Statuses.Single(status => status.Name == "broken");
        Assert.False(broken.Connected);
        Assert.Contains("executable not found", broken.Problem);

        Assert.True(catalog.Statuses.Single(status => status.Name == "files").Connected);
    }

    [Fact]
    public async Task InitializeAsync_ReportsAServerConfiguredWithNeitherCommandNorUrl()
    {
        var catalog = CreateCatalog(
            Enabled(new McpServerOptions { Name = "empty" }),
            (_, _) => throw new InvalidOperationException("should not connect"));

        await catalog.InitializeAsync(default);

        Assert.Contains("neither Command nor Url", Assert.Single(catalog.Statuses).Problem);
    }

    [Fact]
    public async Task InitializeAsync_ReportsAServerConfiguredWithBoth()
    {
        var server = Server();
        server.Url = "https://example.test/mcp";

        var catalog = CreateCatalog(
            Enabled(server),
            (_, _) => throw new InvalidOperationException("should not connect"));

        await catalog.InitializeAsync(default);

        Assert.Contains("pick one", Assert.Single(catalog.Statuses).Problem);
    }

    [Fact]
    public async Task InitializeAsync_RefusesASecondServerWithTheSameName()
    {
        // Two servers under one name would make a namespaced tool name ambiguous.
        var catalog = CreateCatalog(
            Enabled(Server("files"), Server("files")),
            (_, _) => Task.FromResult<IMcpSession>(new FakeMcpSession()));

        await catalog.InitializeAsync(default);

        Assert.Single(catalog.GetTools());
        Assert.Contains(
            "already configured",
            catalog.Statuses.Last(status => status.Name == "files").Problem);
    }

    // ---------- filtering ----------

    [Fact]
    public async Task InitializeAsync_HonoursAPerServerAllowList()
    {
        var session = new FakeMcpSession();
        session.Tools.Add(new McpToolDescriptor("write_file", "Writes.", """{"type":"object"}"""));

        var server = Server();
        server.AllowedTools = ["read_file"];

        var catalog = CreateCatalog(
            Enabled(server), (_, _) => Task.FromResult<IMcpSession>(session));

        await catalog.InitializeAsync(default);

        Assert.Equal("mcp__files__read_file", Assert.Single(catalog.GetTools()).Name);
    }

    [Fact]
    public async Task InitializeAsync_ExposesEveryToolWhenNoAllowListIsGiven()
    {
        var session = new FakeMcpSession();
        session.Tools.Add(new McpToolDescriptor("write_file", "Writes.", """{"type":"object"}"""));

        var catalog = CreateCatalog(
            Enabled(Server()), (_, _) => Task.FromResult<IMcpSession>(session));

        await catalog.InitializeAsync(default);

        // Exposure is not permission: no agent can call these until a grant names it.
        Assert.Equal(2, catalog.GetTools().Count);
    }

    [Fact]
    public async Task InitializeAsync_SkipsAToolWhoseSchemaCannotBeRead()
    {
        var session = new FakeMcpSession();
        session.Tools.Add(new McpToolDescriptor("broken", "Broken schema.", "{ not json"));

        var catalog = CreateCatalog(
            Enabled(Server()), (_, _) => Task.FromResult<IMcpSession>(session));

        await catalog.InitializeAsync(default);

        // Registering it would mean a tool that fails validation on every call.
        Assert.Equal("mcp__files__read_file", Assert.Single(catalog.GetTools()).Name);
    }

    [Fact]
    public async Task InitializeAsync_SkipsAToolWhoseSchemaIsNotAnObject()
    {
        var session = new FakeMcpSession();
        session.Tools.Add(new McpToolDescriptor("odd", "Odd schema.", "\"a string\""));

        var catalog = CreateCatalog(
            Enabled(Server()), (_, _) => Task.FromResult<IMcpSession>(session));

        await catalog.InitializeAsync(default);

        Assert.Single(catalog.GetTools());
    }

    [Fact]
    public async Task InitializeAsync_ReportsAServerWhoseToolListingFails()
    {
        var session = new FakeMcpSession
        {
            ThrowOnList = new InvalidOperationException("protocol error"),
        };

        var catalog = CreateCatalog(
            Enabled(Server()), (_, _) => Task.FromResult<IMcpSession>(session));

        await catalog.InitializeAsync(default);

        Assert.Empty(catalog.GetTools());
        Assert.Contains("protocol error", Assert.Single(catalog.Statuses).Problem);
    }

    [Fact]
    public async Task InitializeAsync_RecordsWhichAgentsAServerIsGrantedTo()
    {
        var catalog = CreateCatalog(
            Enabled(Server("files", "developer", "researcher")),
            (_, _) => Task.FromResult<IMcpSession>(new FakeMcpSession()));

        await catalog.InitializeAsync(default);

        Assert.Equal(
            ["developer", "researcher"],
            Assert.Single(catalog.Statuses).GrantedTo);
    }

    [Fact]
    public async Task DisposeAsync_ClosesEverySession()
    {
        var session = new FakeMcpSession();

        var catalog = CreateCatalog(
            Enabled(Server()), (_, _) => Task.FromResult<IMcpSession>(session));

        await catalog.InitializeAsync(default);
        await catalog.DisposeAsync();

        Assert.True(session.Disposed);
    }
}
