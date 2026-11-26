using System.Net.Http.Json;
using System.Text.Json;

namespace Agenvory.IntegrationTests.Api;

public class ToolEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public ToolEndpointTests(AgenvoryApiFactory factory) => _factory = factory;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ListTools_ReturnsTheRegisteredToolsWithTheirSchemas()
    {
        var client = _factory.CreateClient();

        var tools = await client.GetFromJsonAsync<JsonElement>("/api/v1/tools", Json);
        var byName = tools.EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!);

        Assert.Contains("file_read", byName.Keys);
        Assert.Contains("file_write", byName.Keys);

        var schema = JsonDocument.Parse(
            byName["file_read"].GetProperty("inputSchema").GetString()!).RootElement;

        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ListTools_SaysWhichToolsNeedApproval()
    {
        var client = _factory.CreateClient();

        var tools = await client.GetFromJsonAsync<JsonElement>("/api/v1/tools", Json);

        Assert.All(
            tools.EnumerateArray(),
            tool => Assert.False(tool.GetProperty("requiresApproval").GetBoolean()));
    }

    [Fact]
    public async Task ListedToolNames_MatchWhatTheAgentsAskFor()
    {
        var client = _factory.CreateClient();

        var tools = await client.GetFromJsonAsync<JsonElement>("/api/v1/tools", Json);
        var toolNames = tools.EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!)
            .ToHashSet();

        var agents = await client.GetFromJsonAsync<JsonElement>("/api/v1/agents", Json);
        var developerTools = agents.EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == "developer")
            .GetProperty("allowedTools")
            .EnumerateArray()
            .Select(t => t.GetString()!)
            .ToList();

        // The developer agent's permissions resolve to tools that actually exist, so it
        // can really use them rather than naming something unregistered.
        Assert.All(developerTools, tool => Assert.Contains(tool, toolNames));
    }
}
