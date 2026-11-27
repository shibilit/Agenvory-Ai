using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Enums;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// The read side: run history and per-run detail, against the in-memory repository
/// double. The real repository is covered against PostgreSQL in <c>Persistence/</c>.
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

    /// <summary>Puts a finished run in the repository, as the Worker would.</summary>
    private async Task<Guid> GivenACompletedRunAsync(string userInput = "Compare gym software")
    {
        var runId = Guid.NewGuid();

        _factory.Runs.Seed(runId, userInput);

        await _factory.Runs.CompleteAsync(
            new RunResult(
                RunId: runId,
                Status: RunStatus.Completed,
                Goal: "Compare gym management software",
                FinalOutput: "# Gym software comparison",
                Executions:
                [
                    new TaskExecution(
                        "plan", "planner", "Produce the task plan.",
                        ExecutionStatus.Completed, 1, string.Empty,
                        InputTokens: 50, OutputTokens: 100, Model: "claude-opus-5-5",
                        DurationMs: 8_100, Attempts: 1),
                    new TaskExecution(
                        "t1", "researcher", "Find five vendors",
                        ExecutionStatus.Completed, 2, "Found five.",
                        InputTokens: 50, OutputTokens: 100, Model: "claude-opus-5-5",
                        DurationMs: 9_000, Attempts: 1),
                    new TaskExecution(
                        "t2", "writer", "Write the report",
                        ExecutionStatus.Completed, 3, "# Gym software comparison",
                        InputTokens: 50, OutputTokens: 100, Model: "claude-opus-5-5",
                        DurationMs: 12_000, Attempts: 1),
                ],
                InputTokens: 150,
                OutputTokens: 300,
                DurationMs: 29_100,
                ReviewIterations: 0,
                ReviewApproved: true),
            estimatedCostUsd: 0.0066m,
            default);

        return runId;
    }

    [Fact]
    public async Task GetRun_ReturnsThePersistedRunWithItsExecutions()
    {
        var runId = await GivenACompletedRunAsync();
        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/api/v1/runs/{runId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        Assert.Equal("# Gym software comparison", body.GetProperty("finalOutput").GetString());
        Assert.True(body.GetProperty("reviewApproved").GetBoolean());
        Assert.Equal(0.0066m, body.GetProperty("estimatedCostUsd").GetDecimal());

        Assert.Equal(
            ["plan", "t1", "t2"],
            body.GetProperty("executions").EnumerateArray()
                .Select(execution => execution.GetProperty("taskId").GetString())
                .ToList());
    }

    [Fact]
    public async Task GetRun_IsHowACallerFollowsAnAcceptedRun()
    {
        var client = _factory.CreateClient();

        var accepted = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        var runId = accepted.GetProperty("runId").GetGuid();

        // The run is queued and not yet executed, so this is a 404 until the worker
        // writes it. The accept response's Location header points here.
        var response = await client.GetAsync($"/api/v1/runs/{runId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
        var runId = await GivenACompletedRunAsync();
        var client = _factory.CreateClient();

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
        await GivenACompletedRunAsync("First request");
        var client = _factory.CreateClient();

        var runs = await client.GetFromJsonAsync<JsonElement>("/api/v1/runs", Json);
        var first = runs.EnumerateArray().First();

        Assert.Equal("First request", first.GetProperty("userInput").GetString());
        Assert.Equal("Completed", first.GetProperty("status").GetString());

        // The list is for scanning; the deliverable is on the detail endpoint.
        Assert.False(first.TryGetProperty("finalOutput", out _));
        Assert.False(first.TryGetProperty("executions", out _));
    }
}
