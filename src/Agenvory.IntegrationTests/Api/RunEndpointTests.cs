using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Interfaces;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// Drives the real orchestrator and the real agents through the host, with only the
/// model call faked. The fake answers per agent, so a whole run plays out end to end.
/// </summary>
public class RunEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public RunEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.Provider.Reset();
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

    /// <summary>Answers each agent in turn, so the fake plays a whole run.</summary>
    private void ScriptRun(string plan, Dictionary<string, string>? outputs = null)
    {
        _factory.Provider.RespondWith = request =>
        {
            var content = request.AgentName switch
            {
                "planner" => plan,
                _ when outputs is not null && outputs.TryGetValue(request.AgentName!, out var o) => o,
                "reviewer" => "VERDICT: APPROVED\n\nFindings: none.",
                _ => $"Output from {request.AgentName}.",
            };

            return new AIResponse(content, 50, 100, "claude-opus-5-5", StopReason: "end_turn");
        };
    }

    // ---------- planning ----------

    [Fact]
    public async Task PlanRun_ReturnsTheValidatedPlanWithItsExecutionLevels()
    {
        ScriptRun(WriteThenReviewPlan);
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Compare gym management software" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("valid").GetBoolean());
        Assert.Equal("Compare gym management software", body.GetProperty("goal").GetString());
        Assert.Equal(3, body.GetProperty("tasks").GetArrayLength());

        // Three sequential tasks means three levels of one task each.
        var levels = body.GetProperty("executionLevels");
        Assert.Equal(3, levels.GetArrayLength());
        Assert.Equal("t1", levels[0][0].GetString());
    }

    [Fact]
    public async Task PlanRun_GroupsIndependentTasksIntoOneLevel()
    {
        ScriptRun("""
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
        Assert.Equal("c", levels[1][0].GetString());
    }

    [Fact]
    public async Task PlanRun_Returns422ForAPlanThatCannotBeExecuted()
    {
        ScriptRun("""
            { "goal": "g", "tasks": [
              { "id": "t1", "agent": "archivist", "description": "Do it", "dependsOn": [] }
            ] }
            """);
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Do something" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        // The planner's output failed its contract; the client's request was fine.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.False(body.GetProperty("valid").GetBoolean());
        Assert.Contains(
            "unknown agent 'archivist'",
            body.GetProperty("errors")[0].GetString());
    }

    [Fact]
    public async Task PlanRun_Returns422WhenThePlannerDoesNotReturnJson()
    {
        ScriptRun("I would rather not make a plan.");
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs/plan", new { message = "Do something" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    // ---------- execution ----------

    [Fact]
    public async Task StartRun_ExecutesThePlanAndReturnsTheDeliverable()
    {
        ScriptRun(WriteThenReviewPlan, new Dictionary<string, string>
        {
            ["writer"] = "# Gym software comparison\n\nVendor B wins on price.",
        });
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        Assert.Equal(
            "# Gym software comparison\n\nVendor B wins on price.",
            body.GetProperty("finalOutput").GetString());
        Assert.True(body.GetProperty("reviewApproved").GetBoolean());
        Assert.Equal(0, body.GetProperty("reviewIterations").GetInt32());
        Assert.NotEqual(Guid.Empty, body.GetProperty("runId").GetGuid());
    }

    [Fact]
    public async Task StartRun_ReportsEveryAgentExecutionIncludingPlanning()
    {
        ScriptRun(WriteThenReviewPlan);
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        var executions = body.GetProperty("executions").EnumerateArray().ToList();

        Assert.Equal(
            ["plan", "t1", "t2", "t3"],
            executions.Select(e => e.GetProperty("taskId").GetString()).ToList());
        Assert.All(executions, e =>
            Assert.Equal("Completed", e.GetProperty("status").GetString()));
        Assert.Equal("planner", executions[0].GetProperty("agent").GetString());
        Assert.Equal(1, executions[1].GetProperty("attempts").GetInt32());
    }

    [Fact]
    public async Task StartRun_AggregatesTokensAndCostAcrossTheWholeRun()
    {
        ScriptRun(WriteThenReviewPlan);
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym management software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        // Four calls at 50 in / 100 out each.
        Assert.Equal(200, body.GetProperty("inputTokens").GetInt32());
        Assert.Equal(400, body.GetProperty("outputTokens").GetInt32());

        // 4 x (50 * 4 + 100 * 20) / 1e6
        Assert.Equal(0.00880000m, body.GetProperty("estimatedCostUsd").GetDecimal());
    }

    [Fact]
    public async Task StartRun_HonoursASuppliedRunId()
    {
        var runId = Guid.NewGuid();
        ScriptRun(WriteThenReviewPlan);
        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym software", runId }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(runId, body.GetProperty("runId").GetGuid());
    }

    [Fact]
    public async Task StartRun_ReportsAFailedRunWithTheTaskThatBrokeIt()
    {
        _factory.Provider.RespondWith = request => request.AgentName switch
        {
            "planner" => new AIResponse(
                WriteThenReviewPlan, 50, 100, "claude-opus-5-5", StopReason: "end_turn"),

            // The researcher is declined, so the writer has nothing to work from.
            "researcher" => new AIResponse(
                "", 20, 0, "claude-opus-5-5", StopReason: "refusal", IsRefusal: true),

            _ => new AIResponse("output", 50, 100, "claude-opus-5-5", StopReason: "end_turn"),
        };

        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal("Failed", body.GetProperty("status").GetString());
        Assert.Contains("Task 't1' (researcher) failed", body.GetProperty("failureReason").GetString());

        var executions = body.GetProperty("executions").EnumerateArray()
            .ToDictionary(e => e.GetProperty("taskId").GetString()!);

        Assert.Equal("Failed", executions["t1"].GetProperty("status").GetString());
        Assert.Equal("Skipped", executions["t2"].GetProperty("status").GetString());
        Assert.Equal("Skipped", executions["t3"].GetProperty("status").GetString());
    }

    [Fact]
    public async Task StartRun_FailsCleanlyWhenThePlanIsUnusable()
    {
        ScriptRun("not a plan");
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Do something" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Failed", body.GetProperty("status").GetString());
        Assert.Contains("no JSON object", body.GetProperty("failureReason").GetString());
    }

    [Fact]
    public async Task StartRun_RunsTheRevisionLoopWhenTheReviewerAsksForChanges()
    {
        var reviewerCalls = 0;

        _factory.Provider.RespondWith = request =>
        {
            var content = request.AgentName switch
            {
                "planner" => WriteThenReviewPlan,
                "reviewer" => ++reviewerCalls == 1
                    ? "VERDICT: REVISE\n\nFindings: the pricing table is wrong."
                    : "VERDICT: APPROVED",
                _ => $"Output from {request.AgentName}.",
            };

            return new AIResponse(content, 50, 100, "claude-opus-5-5", StopReason: "end_turn");
        };

        var client = _factory.CreateClient();

        var body = await (await client.PostAsJsonAsync(
            "/api/v1/runs", new { message = "Compare gym software" }))
            .Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal("Completed", body.GetProperty("status").GetString());
        Assert.Equal(1, body.GetProperty("reviewIterations").GetInt32());
        Assert.True(body.GetProperty("reviewApproved").GetBoolean());
        Assert.Equal(2, reviewerCalls);
    }

    [Theory]
    [InlineData("/api/v1/runs")]
    [InlineData("/api/v1/runs/plan")]
    public async Task Endpoints_RejectAnEmptyMessage(string route)
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(route, new { message = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.Provider.CallCount);
    }
}
