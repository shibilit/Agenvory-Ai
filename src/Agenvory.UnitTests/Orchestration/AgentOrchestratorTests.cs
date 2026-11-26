using Agenvory.Application.Agents;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Enums;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Orchestration;

public class AgentOrchestratorTests
{
    private readonly Dictionary<string, StubAgent> _agents = new(StringComparer.OrdinalIgnoreCase);
    private OrchestratorOptions _options = new();

    private StubAgent Agent(string name) =>
        _agents.TryGetValue(name, out var existing)
            ? existing
            : _agents[name] = new StubAgent(name);

    private AgentOrchestrator Build()
    {
        foreach (var name in AgentNames.All)
        {
            Agent(name);
        }

        var registry = new AgentRegistry(_agents.Values.Cast<IAgent>().ToList());
        var options = Options.Create(_options);

        return new AgentOrchestrator(
            registry,
            new TaskPlanValidator(registry, options),
            options,
            NullLogger<AgentOrchestrator>.Instance);
    }

    private void PlannerReturns(string planJson, int inputTokens = 10, int outputTokens = 20) =>
        Agent(AgentNames.Planner).ThenSucceeds(planJson, inputTokens, outputTokens);

    private static string PlanJson(string tasks, string goal = "Compare gym software") =>
        $$"""{ "goal": "{{goal}}", "tasks": [{{tasks}}] }""";

    private const string ResearchThenWrite = """
        { "id": "t1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
        { "id": "t2", "agent": "writer", "description": "Write the report", "dependsOn": ["t1"] }
        """;

    // ---------- planning ----------

    [Fact]
    public async Task RunAsync_RecordsThePlanningCallAsItsOwnExecution()
    {
        PlannerReturns(PlanJson(ResearchThenWrite), inputTokens: 11, outputTokens: 22);

        var result = await Build().RunAsync("Compare gym software", null, default);

        var planning = result.Executions.Single(e => e.TaskId == AgentOrchestrator.PlanningTaskId);

        Assert.Equal(AgentNames.Planner, planning.Agent);
        Assert.Equal(ExecutionStatus.Completed, planning.Status);
        Assert.Equal(11, planning.InputTokens);
        Assert.Equal(22, planning.OutputTokens);
        Assert.Equal(1, planning.Order);
    }

    [Fact]
    public async Task RunAsync_FailsWhenThePlannerItselfFails()
    {
        Agent(AgentNames.Planner).ThenFails(AgentFailure.ProviderError, true, "model unreachable");

        var result = await Build().RunAsync("Do something", null, default);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("model unreachable", result.FailureReason);
        Assert.Equal(0, Agent(AgentNames.Researcher).CallCount);
    }

    [Fact]
    public async Task RunAsync_FailsWhenThePlanCannotBeParsed()
    {
        PlannerReturns("I am not going to produce JSON today.");

        var result = await Build().RunAsync("Do something", null, default);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("no JSON object", result.FailureReason);
    }

    [Fact]
    public async Task RunAsync_FailsWhenThePlanIsInvalid_WithoutRunningAnything()
    {
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "archivist", "description": "Do it", "dependsOn": [] }
            """));

        var result = await Build().RunAsync("Do something", null, default);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("unknown agent 'archivist'", result.FailureReason);
        Assert.Equal(0, Agent(AgentNames.Writer).CallCount);
    }

    [Fact]
    public async Task PlanAsync_ReturnsTheValidatedPlanWithoutExecutingIt()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));

        var plan = await Build().PlanAsync("Compare gym software", null, default);

        Assert.True(plan.Success);
        Assert.Equal(2, plan.Plan!.Tasks.Count);
        Assert.Equal(0, Agent(AgentNames.Researcher).CallCount);
        Assert.Equal(0, Agent(AgentNames.Writer).CallCount);
    }

    [Fact]
    public async Task RunAsync_UsesTheUserRequestAsTheGoalWhenThePlannerLeavesItBlank()
    {
        PlannerReturns(PlanJson(ResearchThenWrite, goal: ""));

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.Equal("Compare gym software", result.Goal);
    }

    // ---------- execution ----------

    [Fact]
    public async Task RunAsync_ExecutesAChainInDependencyOrder()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher).ThenSucceeds("Found three vendors.");
        Agent(AgentNames.Writer).ThenSucceeds("# Report");

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Equal(
            [AgentOrchestrator.PlanningTaskId, "t1", "t2"],
            result.Executions.Select(e => e.TaskId).ToList());
        Assert.All(result.Executions, e => Assert.Equal(ExecutionStatus.Completed, e.Status));
    }

    [Fact]
    public async Task RunAsync_HandsEachTaskTheOutputOfWhatItDependsOn()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher).ThenSucceeds("Found three vendors.");

        await Build().RunAsync("Compare gym software", null, default);

        var writerCall = Agent(AgentNames.Writer).Calls.Single();

        Assert.Contains("Found three vendors.", writerCall.PreviousResults);
        Assert.Contains("### Output of t1 (researcher)", writerCall.PreviousResults);
        Assert.Equal("Write the report", writerCall.UserRequest);
    }

    [Fact]
    public async Task RunAsync_GivesEachTaskTheOriginalRequestAndGoalAsContext()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));

        await Build().RunAsync("Compare gym software", null, default);

        var call = Agent(AgentNames.Researcher).Calls.Single();

        Assert.Equal("Compare gym software", call.SharedData!["original_request"]);
        Assert.Equal("Compare gym software", call.SharedData["goal"]);
    }

    [Fact]
    public async Task RunAsync_RunsIndependentTasksInTheSameLevel()
    {
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
            { "id": "t2", "agent": "developer", "description": "Review code", "dependsOn": [] },
            { "id": "t3", "agent": "writer", "description": "Write up", "dependsOn": ["t1", "t2"] }
            """));

        var result = await Build().RunAsync("Do both", null, default);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Equal(1, Agent(AgentNames.Researcher).CallCount);
        Assert.Equal(1, Agent(AgentNames.Developer).CallCount);

        var writerResults = Agent(AgentNames.Writer).Calls.Single().PreviousResults;

        // Both branches reach the task that joins them.
        Assert.Contains("### Output of t1 (researcher)", writerResults);
        Assert.Contains("### Output of t2 (developer)", writerResults);
    }

    [Fact]
    public async Task RunAsync_CarriesTheSuppliedRunIdThroughToEveryAgent()
    {
        var runId = Guid.NewGuid();
        PlannerReturns(PlanJson(ResearchThenWrite));

        var result = await Build().RunAsync("Compare gym software", runId, default);

        Assert.Equal(runId, result.RunId);
        Assert.Equal(runId, Agent(AgentNames.Researcher).Calls.Single().RunId);
        Assert.Equal(runId, Agent(AgentNames.Planner).Calls.Single().RunId);
    }

    [Fact]
    public async Task RunAsync_SumsTokensAcrossEveryCallIncludingPlanning()
    {
        PlannerReturns(PlanJson(ResearchThenWrite), inputTokens: 10, outputTokens: 20);
        Agent(AgentNames.Researcher).ThenSucceeds("found", inputTokens: 100, outputTokens: 200);
        Agent(AgentNames.Writer).ThenSucceeds("report", inputTokens: 300, outputTokens: 400);

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.Equal(410, result.InputTokens);
        Assert.Equal(620, result.OutputTokens);
        Assert.Equal(1030, result.TotalTokens);
    }

    // ---------- failure handling ----------

    [Fact]
    public async Task RunAsync_SkipsATaskWhoseDependencyFailed()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher).ThenFails(AgentFailure.Refused, retryable: false, "declined");

        var result = await Build().RunAsync("Compare gym software", null, default);

        var writer = result.Executions.Single(e => e.TaskId == "t2");

        // Running the writer on material that never arrived would produce confident
        // output built on nothing.
        Assert.Equal(ExecutionStatus.Skipped, writer.Status);
        Assert.Contains("depends on t1", writer.FailureReason);
        Assert.Equal(0, Agent(AgentNames.Writer).CallCount);
        Assert.Equal(RunStatus.Failed, result.Status);
    }

    [Fact]
    public async Task RunAsync_StillRunsTasksThatDoNotDependOnTheFailedOne()
    {
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
            { "id": "t2", "agent": "developer", "description": "Review code", "dependsOn": [] }
            """));
        Agent(AgentNames.Researcher).ThenFails(AgentFailure.Refused, false, "declined");

        var result = await Build().RunAsync("Do both", null, default);

        Assert.Equal(ExecutionStatus.Failed, result.Executions.Single(e => e.TaskId == "t1").Status);
        Assert.Equal(ExecutionStatus.Completed, result.Executions.Single(e => e.TaskId == "t2").Status);
        Assert.Equal(RunStatus.Failed, result.Status);
    }

    [Fact]
    public async Task RunAsync_RetriesARetryableFailureAndSucceedsOnTheSecondAttempt()
    {
        _options = new OrchestratorOptions { MaxRetriesPerTask = 1 };
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher)
            .ThenFails(AgentFailure.TimedOut, retryable: true)
            .ThenSucceeds("Found three vendors on the retry.");

        var result = await Build().RunAsync("Compare gym software", null, default);

        var research = result.Executions.Single(e => e.TaskId == "t1");

        Assert.Equal(ExecutionStatus.Completed, research.Status);
        Assert.Equal(2, research.Attempts);
        Assert.Equal(RunStatus.Completed, result.Status);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryARefusal()
    {
        _options = new OrchestratorOptions { MaxRetriesPerTask = 3 };
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher).Always(_ =>
            Agent(AgentNames.Researcher).Failure(AgentFailure.Refused, false, "declined"));

        var result = await Build().RunAsync("Compare gym software", null, default);

        // The identical request would be declined again, so retrying only spends money.
        Assert.Equal(1, result.Executions.Single(e => e.TaskId == "t1").Attempts);
        Assert.Equal(1, Agent(AgentNames.Researcher).CallCount);
    }

    [Fact]
    public async Task RunAsync_StopsRetryingAtTheConfiguredLimit()
    {
        _options = new OrchestratorOptions { MaxRetriesPerTask = 2 };
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher).Always(_ =>
            Agent(AgentNames.Researcher).Failure(AgentFailure.ProviderError, true, "overloaded"));

        var result = await Build().RunAsync("Compare gym software", null, default);

        // One initial attempt plus two retries.
        Assert.Equal(3, result.Executions.Single(e => e.TaskId == "t1").Attempts);
        Assert.Equal(3, Agent(AgentNames.Researcher).CallCount);
        Assert.Equal(RunStatus.Failed, result.Status);
    }

    [Fact]
    public async Task RunAsync_NamesTheFailedTaskAndAgentInTheFailureReason()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Researcher).ThenFails(AgentFailure.Refused, false, "declined");

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.Contains("Task 't1' (researcher) failed", result.FailureReason);
        Assert.Contains("declined", result.FailureReason);
    }

    // ---------- limits ----------

    [Fact]
    public async Task RunAsync_StopsWhenTheTokenBudgetIsReached()
    {
        // Planning spends 9,000; the first task spends 2,000 more and crosses the
        // 10,000 ceiling, so the second is never started.
        _options = new OrchestratorOptions { TotalTokenBudget = 10_000 };
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "researcher", "description": "A", "dependsOn": [] },
            { "id": "t2", "agent": "analyst", "description": "B", "dependsOn": ["t1"] }
            """), inputTokens: 5_000, outputTokens: 4_000);
        Agent(AgentNames.Researcher).ThenSucceeds("found", inputTokens: 1_000, outputTokens: 1_000);

        var result = await Build().RunAsync("Compare gym software", null, default);

        var analyst = result.Executions.Single(e => e.TaskId == "t2");

        Assert.Equal(ExecutionStatus.Skipped, analyst.Status);
        Assert.Contains("token budget", analyst.FailureReason);
        // Not Completed: the plan did not finish, so the deliverable is partial.
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("10000-token budget", result.FailureReason);
        Assert.Equal(0, Agent(AgentNames.Analyst).CallCount);
    }

    [Fact]
    public async Task RunAsync_FailsTheRunWhenItExceedsItsWallClockLimit()
    {
        // Set directly rather than through configuration: the production range forbids
        // a one-second ceiling, which is exactly what makes this testable.
        _options = new OrchestratorOptions { RunTimeoutSeconds = 1 };
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Planner).Delay = TimeSpan.FromSeconds(20);

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("exceeded its 1s limit", result.FailureReason);
    }

    [Fact]
    public async Task RunAsync_PropagatesCancellationOfTheRunByTheCaller()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));
        Agent(AgentNames.Planner).Delay = TimeSpan.FromSeconds(20);
        using var cancellation = new CancellationTokenSource();

        var run = Build().RunAsync("Compare gym software", null, cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task RunAsync_RejectsAnEmptyRequest(string? request)
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => Build().RunAsync(request!, null, default));
    }

    // ---------- the deliverable ----------

    [Fact]
    public async Task RunAsync_PrefersTheWritersOutputAsTheDeliverable()
    {
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "writer", "description": "Write up", "dependsOn": [] },
            { "id": "t2", "agent": "analyst", "description": "Sanity check", "dependsOn": ["t1"] }
            """));
        Agent(AgentNames.Writer).ThenSucceeds("# The report");
        Agent(AgentNames.Analyst).ThenSucceeds("Looks consistent.");

        var result = await Build().RunAsync("Compare gym software", null, default);

        // The analyst ran last, but the report is what the user asked for.
        Assert.Equal("# The report", result.FinalOutput);
    }

    [Fact]
    public async Task RunAsync_FallsBackToTheLastCompletedTaskWhenNoWriterRan()
    {
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
            { "id": "t2", "agent": "analyst", "description": "Compare them", "dependsOn": ["t1"] }
            """));
        Agent(AgentNames.Researcher).ThenSucceeds("Found vendors.");
        Agent(AgentNames.Analyst).ThenSucceeds("Vendor B wins on price.");

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.Equal("Vendor B wins on price.", result.FinalOutput);
    }

    [Fact]
    public async Task RunAsync_NeverReturnsTheReviewersCommentaryAsTheDeliverable()
    {
        PlannerReturns(PlanJson("""
            { "id": "t1", "agent": "writer", "description": "Write up", "dependsOn": [] },
            { "id": "t2", "agent": "reviewer", "description": "Check it", "dependsOn": ["t1"] }
            """));
        Agent(AgentNames.Writer).ThenSucceeds("# The report");
        Agent(AgentNames.Reviewer).ThenSucceeds("VERDICT: APPROVED\n\nFindings: none.");

        var result = await Build().RunAsync("Compare gym software", null, default);

        // The review is about the work, not the work itself.
        Assert.Equal("# The report", result.FinalOutput);
    }

    [Fact]
    public async Task RunAsync_ExposesThePlanOnTheResult()
    {
        PlannerReturns(PlanJson(ResearchThenWrite));

        var result = await Build().RunAsync("Compare gym software", null, default);

        Assert.NotNull(result.Plan);
        Assert.Equal(["t1", "t2"], result.Plan!.Tasks.Select(t => t.Id).ToList());
    }
}
