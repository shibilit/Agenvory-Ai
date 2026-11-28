using System.Net.Http.Json;
using System.Text.Json;

namespace Agenvory.IntegrationTests.Api;

public class McpEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public McpEndpointTests(AgenvoryApiFactory factory) => _factory = factory;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetMcpStatus_ReportsMcpOffWhenNothingIsConfigured()
    {
        var client = _factory.CreateClient();

        var body = await client.GetFromJsonAsync<JsonElement>("/api/v1/mcp", Json);

        // Off unless asked for: every connected server adds tools the model can see.
        Assert.False(body.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, body.GetProperty("configuredServers").GetInt32());
        Assert.Equal(0, body.GetProperty("connectedServers").GetInt32());
        Assert.Empty(body.GetProperty("servers").EnumerateArray());
    }

    [Fact]
    public async Task TheToolCatalogue_HasOnlyBuiltInToolsWhenMcpIsOff()
    {
        var client = _factory.CreateClient();

        var tools = await client.GetFromJsonAsync<JsonElement>("/api/v1/tools", Json);
        var names = tools.EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!)
            .ToList();

        Assert.Equal(
            ["file_read", "file_write", "memory_search", "memory_write"], names);
        Assert.DoesNotContain(names, name => name.StartsWith("mcp__", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AgentPermissions_NameNoMcpToolsByDefault()
    {
        var client = _factory.CreateClient();

        var agents = await client.GetFromJsonAsync<JsonElement>("/api/v1/agents", Json);

        // An agent can only reach an MCP tool once configuration grants it one, so with
        // MCP off no agent advertises any.
        foreach (var agent in agents.EnumerateArray())
        {
            Assert.DoesNotContain(
                agent.GetProperty("allowedTools").EnumerateArray()
                    .Select(tool => tool.GetString()!),
                name => name.StartsWith("mcp__", StringComparison.Ordinal));
        }
    }
}
