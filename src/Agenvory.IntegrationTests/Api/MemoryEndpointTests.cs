using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Domain.Enums;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// The memory endpoints through the real host. This is the surface an operator curates
/// memory with, so what it reports has to match what a run will actually be given.
/// </summary>
public class MemoryEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AgenvoryApiFactory _factory;

    public MemoryEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.ResetDoubles();
    }

    private StoredMemory Seed(
        string content,
        string? category = null,
        MemorySource source = MemorySource.Operator,
        DateTimeOffset? expiresAt = null,
        Guid? runId = null) =>
        _factory.Memories.Seed(new StoredMemory(
            Guid.NewGuid(), content, category, null, source, runId, expiresAt,
            DateTimeOffset.UtcNow));

    [Fact]
    public async Task CreateMemory_StoresItAndReturnsItsLocation()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/memories", new
        {
            content = "The standard gross margin on hardware is 22%.",
            category = "pricing",
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal(
            $"/api/v1/memories/{id}", response.Headers.Location?.ToString());
        Assert.Equal("pricing", created.GetProperty("category").GetString());
    }

    [Fact]
    public async Task CreateMemory_AttributesItToTheOperatorWhateverTheRequestSays()
    {
        var client = _factory.CreateClient();

        // "source" is not a field on the contract. Even sent, it must not be honoured:
        // provenance a writer can choose is not provenance.
        var response = await client.PostAsJsonAsync("/api/v1/memories", new
        {
            content = "A fact recorded by hand.",
            source = "Agent",
        });

        var created = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Operator", created.GetProperty("source").GetString());
    }

    [Fact]
    public async Task CreateMemory_RejectsBlankContent()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/memories", new { content = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateMemory_ReportsInvalidMetadataAsAValidationProblem()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/memories", new
        {
            content = "A fact.",
            metadata = "{not json",
        });

        // A 400 naming the field, not a 500 from the jsonb column.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("JSON", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ListMemories_ReturnsWhatIsStoredNewestFirst()
    {
        Seed("Older fact.");
        await Task.Delay(5);
        Seed("Newer fact.");

        var client = _factory.CreateClient();
        var listed = await client.GetFromJsonAsync<JsonElement>("/api/v1/memories", Json);

        var contents = listed.EnumerateArray()
            .Select(m => m.GetProperty("content").GetString())
            .ToList();

        Assert.Equal(["Newer fact.", "Older fact."], contents);
    }

    [Fact]
    public async Task ListMemories_HidesExpiredOnesUnlessAsked()
    {
        Seed("Current price list.");
        Seed("Last year's price list.", expiresAt: DateTimeOffset.UtcNow.AddDays(-1));

        var client = _factory.CreateClient();

        var live = await client.GetFromJsonAsync<JsonElement>("/api/v1/memories", Json);
        Assert.Single(live.EnumerateArray());

        var all = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/memories?includeExpired=true", Json);
        Assert.Equal(2, all.EnumerateArray().Count());

        // Flagged rather than silently included, so an operator can see at a glance
        // which rows a run would no longer be given.
        Assert.Contains(
            all.EnumerateArray(), m => m.GetProperty("expired").GetBoolean());
    }

    [Fact]
    public async Task ListMemories_FiltersByCategory()
    {
        Seed("Margin is 22%.", category: "pricing");
        Seed("Renewal is in June.", category: "contracts");

        var client = _factory.CreateClient();
        var listed = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/memories?category=contracts", Json);

        var only = Assert.Single(listed.EnumerateArray());
        Assert.Equal("contracts", only.GetProperty("category").GetString());
    }

    [Fact]
    public async Task SearchMemories_ReturnsRankedMatchesWithTheirProvenance()
    {
        var runId = Guid.NewGuid();
        Seed("Acme leads the Kochi gym market.", source: MemorySource.Agent, runId: runId);
        Seed("The office coffee machine needs servicing.");

        var client = _factory.CreateClient();
        var result = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/memories/search?q=Kochi%20gym%20market", Json);

        Assert.Equal(1, result.GetProperty("count").GetInt32());

        var match = result.GetProperty("matches")[0];
        Assert.True(match.GetProperty("rank").GetDouble() > 0d);
        Assert.Equal("Agent", match.GetProperty("memory").GetProperty("source").GetString());
        Assert.Equal(
            runId, match.GetProperty("memory").GetProperty("createdByRunId").GetGuid());
    }

    [Fact]
    public async Task SearchMemories_SkipsExpiredOnes()
    {
        Seed("The launch discount is 30%.", expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1));

        var client = _factory.CreateClient();
        var result = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/memories/search?q=launch%20discount", Json);

        // Search is the recall path, and this endpoint exists so an operator can see
        // exactly what a run would get. Showing an expired memory here would make it
        // lie about that.
        Assert.Equal(0, result.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task SearchMemories_WithNoQuery_ReturnsTheMostRecent()
    {
        Seed("A standing fact.");

        var client = _factory.CreateClient();
        var result = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/memories/search", Json);

        Assert.Equal(1, result.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task GetMemory_ReturnsOne()
    {
        var seeded = Seed("Head office is in Kochi.");

        var client = _factory.CreateClient();
        var found = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/memories/{seeded.Id}", Json);

        Assert.Equal("Head office is in Kochi.", found.GetProperty("content").GetString());
    }

    [Fact]
    public async Task GetMemory_ReportsAnUnknownIdAsNotFound()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/v1/memories/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteMemory_RemovesItAndThenReportsItMissing()
    {
        var seeded = Seed("Recorded in error.");

        var client = _factory.CreateClient();

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/v1/memories/{seeded.Id}")).StatusCode);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/v1/memories/{seeded.Id}")).StatusCode);
    }

    [Fact]
    public async Task DeleteMemory_ReportsAnUnknownIdAsNotFound()
    {
        var client = _factory.CreateClient();

        var response = await client.DeleteAsync($"/api/v1/memories/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheMemoryToolsAppearInTheToolCatalogue()
    {
        var client = _factory.CreateClient();

        var tools = await client.GetFromJsonAsync<JsonElement>("/api/v1/tools", Json);
        var names = tools.EnumerateArray()
            .Select(t => t.GetProperty("name").GetString())
            .ToList();

        Assert.Contains("memory_search", names);
        Assert.Contains("memory_write", names);
    }

    [Fact]
    public async Task TheAnalystReportsTheMemoryToolsAmongItsEffectivePermissions()
    {
        var client = _factory.CreateClient();

        var analyst = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/agents/analyst", Json);

        var tools = analyst.GetProperty("allowedTools")
            .EnumerateArray()
            .Select(t => t.GetString())
            .ToList();

        // This endpoint is what an operator audits permissions with, so it has to show
        // that the Analyst can reach memory — including the write tool, which is inert
        // until Memory:AllowAgentWrites is on but is still granted.
        Assert.Contains("memory_search", tools);
        Assert.Contains("memory_write", tools);
    }
}
