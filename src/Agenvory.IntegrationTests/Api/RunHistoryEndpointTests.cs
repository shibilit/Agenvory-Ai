using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Interfaces;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// The run endpoints' persistence behaviour and the history reads, against the
/// in-memory repository double. The real repository is covered against PostgreSQL in
/// <c>Persistence/</c>.
/// </summary>
public class RunHistoryEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public RunHistoryEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.ResetDoubles();
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string Plan = """
        {
          "goal": "Compare gym management software",
          "tasks": [
            { "id": "t1", "agent": "researcher", "description": "Find five vendors", "dependsOn": [] },
            { "id": "t2", "agent": "writer", "description": "Write the report", "dependsOn": ["t1"] }
          ]
        }
        """;

    private void ScriptRun()
    {
        _factory.Provider.RespondWith = request => new AIResponse(
            request.AgentName == "planner" ? Plan : $"Output from {request.AgentName}.",
            50, 100, "claude-opus-5-5", StopReason: "end_turn");
    }

    [Fact]
    public async Task StartRun_CreatesTheRunBeforeExecuting_AndCompletesItAfter()
    {
        ScriptRun();
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        var runId = body.GetProperty("runId").GetGuid();

        // Started before any agent ran, so the run is visible while it is going and the
        // usage ledger has a run id to correlate against.
        Assert.Equal([runId], _factory.Runs.Started);
        Assert.Single(_factory.Runs.Completed);
        Assert.Equal(runId, _factory.Runs.Completed[0].RunId);
    }

    [Fact]
    public async Task StartRun_PersistsTheEstimatedCostAlongsideTheRun()
    {
        ScriptRun();
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new { message = "Compare gym software" });

        // Three calls at 50 in / 100 out on claude-opus-5-5.
        Assert.Equal(0.00660000m, _factory.Runs.CompletedCosts.Single());
    }

    [Fact]
    public async Task StartRun_PersistsAFailedRunToo()
    {
        _factory.Provider.RespondWith = _ => new AIResponse(
            "not a plan", 50, 100, "claude-opus-5-5", StopReason: "end_turn");

        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new { message = "Do something" });

        // A run that failed at planning still happened and still cost money.
        var completed = Assert.Single(_factory.Runs.Completed);
        Assert.Equal(Domain.Enums.RunStatus.Failed, completed.Status);
    }

    [Fact]
    public async Task StartRun_AttachesTheRunToAConversationWhenGiven()
    {
        ScriptRun();
        var conversationId = Guid.NewGuid();
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync("/api/v1/runs", new
        {
            message = "Compare gym software",
            conversationId,
        })).Content.ReadFromJsonAsync<JsonElement>(Json);

        var run = await _factory.Runs.FindAsync(body.GetProperty("runId").GetGuid(), default);

        Assert.Equal(conversationId, run!.ConversationId);
    }

    [Fact]
    public async Task GetRun_ReturnsThePersistedRunWithItsExecutions()
    {
        ScriptRun();
        var client = _factory.CreateClient();

        var started = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        var runId = started.GetProperty("runId").GetGuid();

        var response = await client.GetAsync($"/api/v1/runs/{runId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        Assert.Equal(
            ["plan", "t1", "t2"],
            body.GetProperty("executions").EnumerateArray()
                .Select(e => e.GetProperty("taskId").GetString()).ToList());
    }

    [Fact]
    public async Task GetRun_Returns404ForARunThisOrganizationDoesNotHave()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/v1/runs/{Guid.NewGuid()}");

        // Indistinguishable from a run belonging to another tenant, which is the point.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetRunExecutions_ReturnsWhatEachAgentDidInOrder()
    {
        ScriptRun();
        var client = _factory.CreateClient();

        var started = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        var runId = started.GetProperty("runId").GetGuid();

        var executions = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/runs/{runId}/executions", Json);

        var rows = executions.EnumerateArray().ToList();

        Assert.Equal(3, rows.Count);
        Assert.Equal("planner", rows[0].GetProperty("agent").GetString());
        Assert.Equal("researcher", rows[1].GetProperty("agent").GetString());
        Assert.Equal(1, rows[1].GetProperty("attempts").GetInt32());
    }

    [Fact]
    public async Task GetRunExecutions_Returns404ForAnUnknownRun()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/v1/runs/{Guid.NewGuid()}/executions");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ListRuns_ReturnsTheHistoryWithoutTheFullOutput()
    {
        ScriptRun();
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new { message = "First request" });

        var runs = await client.GetFromJsonAsync<JsonElement>("/api/v1/runs", Json);
        var first = runs.EnumerateArray().First();

        Assert.Equal("First request", first.GetProperty("userInput").GetString());
        Assert.Equal("Completed", first.GetProperty("status").GetString());

        // The list is for scanning; the deliverable is on the detail endpoint.
        Assert.False(first.TryGetProperty("finalOutput", out _));
        Assert.False(first.TryGetProperty("executions", out _));
    }
}
