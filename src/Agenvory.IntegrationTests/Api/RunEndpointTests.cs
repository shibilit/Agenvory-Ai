using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Domain.Enums;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// The run endpoints as they behave now: accepting work, not performing it.
/// </summary>
/// <remarks>
/// <c>POST /api/v1/runs</c> hands the run to the queue and returns. Execution belongs
/// to the Worker, and is covered end to end against a real PostgreSQL in
/// <c>Persistence/RunProcessorTests</c> — asserting it here would only be asserting
/// against a fake.
/// </remarks>
public class RunEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public RunEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.ResetDoubles();
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string WriteThenReviewPlan = """
        {
          "goal": "Compare gym management software",
          "tasks": [
            { "id": "t1", "agent": "researcher", "description": "Find five vendors", "dependsOn": [] },
            { "id": "t2", "agent": "writer", "description": "Write the report", "dependsOn": ["t1"] },
            { "id": "t3", "agent": "reviewer", "description": "Review it", "dependsOn": ["t2"] }
          ]
        }
        """;

    private void ScriptPlanner(string plan) =>
        _factory.Provider.RespondWith = request => new AIResponse(
            request.AgentName == "planner" ? plan : $"Output from {request.AgentName}.",
            50, 100, "claude-opus-5-5", StopReason: "end_turn");

    // ---------- accepting a run ----------

    [Fact]
    public async Task StartRun_Returns202AndTheRunId()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        // 202, not 200: the work is accepted, not done.
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("Queued", body.GetProperty("status").GetString());
        Assert.False(body.GetProperty("alreadyQueued").GetBoolean());

        var runId = body.GetProperty("runId").GetGuid();
        Assert.NotEqual(Guid.Empty, runId);

        // The Location header points at where the result will appear.
        Assert.Equal($"/api/v1/runs/{runId}", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task StartRun_DoesNotWaitForTheRunToExecute()
    {
        ScriptPlanner(WriteThenReviewPlan);
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new { message = "Compare gym software" });

        // Nothing was planned or executed inside the request — that is the whole point
        // of the change. The model was never called.
        Assert.Equal(0, _factory.Provider.CallCount);
        Assert.Empty(_factory.Runs.Completed);
    }

    [Fact]
    public async Task StartRun_QueuesTheRequestWithItsConversationAndUser()
    {
        var conversationId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new
        {
            message = "Compare gym software",
            conversationId,
            userId,
        });

        var queued = Assert.Single(_factory.Queue.Enqueued);
        Assert.Equal("Compare gym software", queued.UserInput);
        Assert.Equal(conversationId, queued.ConversationId);
        Assert.Equal(userId, queued.UserId);
    }

    [Fact]
    public async Task StartRun_AcceptsTheSameRunIdOnlyOnce()
    {
        var runId = Guid.NewGuid();
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new { message = "First", runId });

        var second = await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Second", runId });
        var body = await second.Content.ReadFromJsonAsync<JsonElement>(Json);

        // A client retrying a timed-out POST must not start a second run.
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.True(body.GetProperty("alreadyQueued").GetBoolean());
        Assert.Single(_factory.Queue.Enqueued);
    }

    [Fact]
    public async Task StartRun_HonoursASuppliedRunId()
    {
        var runId = Guid.NewGuid();
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym software", runId }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(runId, body.GetProperty("runId").GetGuid());
    }

    [Fact]
    public async Task StartRun_RejectsAnEmptyMessage()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/runs", new { message = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_factory.Queue.Enqueued);
    }

    // ---------- cancelling ----------

    [Fact]
    public async Task CancelRun_CancelsAQueuedRunOutright()
    {
        var runId = Guid.NewGuid();
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/runs", new { message = "Compare", runId });

        var response = await client.PostAsync($"/api/v1/runs/{runId}/cancel", content: null);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        // Nothing had started, so it can be settled immediately.
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("CancelledImmediately", body.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task CancelRun_AsksTheWorkerToStopARunningRun()
    {
        var runId = Guid.NewGuid();
        _factory.Queue.Seed(runId, RunStatus.Running);

        var client = _factory.CreateClient();

        var response = await client.PostAsync($"/api/v1/runs/{runId}/cancel", content: null);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        // Cooperative: the API cannot reach into the worker and halt it.
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("CancellationRequested", body.GetProperty("outcome").GetString());
        Assert.Contains("asked to stop", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task CancelRun_Returns409ForARunThatHasAlreadyFinished()
    {
        var runId = Guid.NewGuid();
        _factory.Queue.Seed(runId, RunStatus.Completed);

        var client = _factory.CreateClient();

        var response = await client.PostAsync($"/api/v1/runs/{runId}/cancel", content: null);

        // A 200 would imply something was cancelled.
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task CancelRun_Returns404ForAnUnknownRun()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync(
            $"/api/v1/runs/{Guid.NewGuid()}/cancel", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- planning, which is still synchronous ----------

    [Fact]
    public async Task PlanRun_ReturnsTheValidatedPlanWithItsExecutionLevels()
    {
        ScriptPlanner(WriteThenReviewPlan);
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Compare gym management software" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        // Planning is one model call and returns a plan rather than a run, so it stays
        // in the request.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("valid").GetBoolean());
        Assert.Equal(3, body.GetProperty("tasks").GetArrayLength());
        Assert.Equal(3, body.GetProperty("executionLevels").GetArrayLength());
    }

    [Fact]
    public async Task PlanRun_GroupsIndependentTasksIntoOneLevel()
    {
        ScriptPlanner("""
            {
              "goal": "Do two things",
              "tasks": [
                { "id": "a", "agent": "researcher", "description": "Research", "dependsOn": [] },
                { "id": "b", "agent": "developer", "description": "Review code", "dependsOn": [] },
                { "id": "c", "agent": "writer", "description": "Write up", "dependsOn": ["a", "b"] }
              ]
            }
            """);
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Do two things" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        var levels = body.GetProperty("executionLevels");

        Assert.Equal(2, levels.GetArrayLength());
        Assert.Equal(2, levels[0].GetArrayLength());
    }

    [Fact]
    public async Task PlanRun_Returns422ForAPlanThatCannotBeExecuted()
    {
        ScriptPlanner("""
            { "goal": "g", "tasks": [
              { "id": "t1", "agent": "archivist", "description": "Do it", "dependsOn": [] }
            ] }
            """);
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Do something" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(
            "unknown agent 'archivist'",
            body.GetProperty("errors")[0].GetString());
    }

    [Fact]
    public async Task PlanRun_Returns422WhenThePlannerDoesNotReturnJson()
    {
        ScriptPlanner("I would rather not make a plan.");
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Do something" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task PlanRun_RejectsAnEmptyMessage()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/runs/plan", new { message = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.Provider.CallCount);
    }
}
