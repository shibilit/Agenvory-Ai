using System.Collections.Concurrent;
using Agenvory.Application.Agents;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Enums;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Orchestration;

/// <summary>
/// What a run reports while it runs, and what it must keep doing when reporting fails.
/// </summary>
public class OrchestratorProgressTests
{
    private sealed class RecordingProgressSink : IRunProgressSink
    {
        private readonly ConcurrentQueue<RunProgress> _published = new();

        public Exception? Throw { get; set; }

        public IReadOnlyList<RunProgress> Published => _published.ToList();

        public IReadOnlyList<RunStage> Stages => Published.Select(p => p.Stage).ToList();

        public Task PublishAsync(RunProgress progress, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            _published.Enqueue(progress);
            return Task.CompletedTask;
        }
    }

    private readonly Dictionary<string, StubAgent> _agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly RecordingProgressSink _progress = new();
    private OrchestratorOptions _options = new();

    private StubAgent Agent(string name) =>
        _agents.TryGetValue(name, out var existing)
            ? existing
            : _agents[name] = new StubAgent(name);

    private AgentOrchestrator Build() => BuildWith(_progress);

    /// <summary>Builds an orchestrator with a specific sink, or none at all.</summary>
    private AgentOrchestrator BuildWith(IRunProgressSink? progress)
    {
        // Every agent has to exist before the registry is built, or plan validation
        // rejects the plan for naming an unknown agent.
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
            NullLogger<AgentOrchestrator>.Instance,
            memory: null,
            progress: progress);
    }

    private const string ResearchThenWrite = """
        { "id": "t1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
        { "id": "t2", "agent": "writer", "description": "Write it up", "dependsOn": ["t1"] }
        """;

    private void PlannerReturns(string tasks) =>
        Agent(AgentNames.Planner).Always(_ => Agent(AgentNames.Planner).Success(
            $$"""{ "goal": "Compare gym software", "tasks": [{{tasks}}] }"""));

    [Fact]
    public async Task ARun_ReportsTheStagesInOrder()
    {
        PlannerReturns(ResearchThenWrite);

        await Build().RunAsync("Compare gym software", null, default);

        var stages = _progress.Stages;

        Assert.Equal(RunStage.Started, stages[0]);
        Assert.Equal(RunStage.Planning, stages[1]);
        Assert.Equal(RunStage.Planned, stages[2]);
        Assert.Equal(RunStage.Finished, stages[^1]);
    }

    [Fact]
    public async Task EveryTask_ReportsAStartAndAFinish()
    {
        PlannerReturns(ResearchThenWrite);

        await Build().RunAsync("Compare gym software", null, default);

        var started = _progress.Published
            .Where(p => p.Stage == RunStage.TaskStarted)
            .Select(p => p.TaskId)
            .ToList();
        var finished = _progress.Published
            .Where(p => p.Stage == RunStage.TaskFinished)
            .Select(p => p.TaskId)
            .ToList();

        Assert.Equal(["t1", "t2"], started);
        Assert.Equal(["t1", "t2"], finished);
    }

    [Fact]
    public async Task ASkippedTask_IsStillReported()
    {
        PlannerReturns(ResearchThenWrite);
        Agent(AgentNames.Researcher).ThenFails(AgentFailure.Refused, retryable: false);

        await Build().RunAsync("Compare gym software", null, default);

        var skipped = Assert.Single(
            _progress.Published,
            p => p.Stage == RunStage.TaskFinished
                && p.Status == nameof(ExecutionStatus.Skipped));

        // "Nothing more happened" and "this task was skipped because its dependency
        // failed" look identical to a watcher otherwise, and the second is the one worth
        // seeing. A skipped task reports no start, because it never started.
        Assert.Equal("t2", skipped.TaskId);
        Assert.DoesNotContain("t2", _progress.Published
            .Where(p => p.Stage == RunStage.TaskStarted)
            .Select(p => p.TaskId));
    }

    [Fact]
    public async Task TheFinalReport_CarriesTheRunsOwnStatus()
    {
        PlannerReturns(ResearchThenWrite);
        Agent(AgentNames.Researcher).ThenFails(AgentFailure.Refused, retryable: false);

        var result = await Build().RunAsync("Compare gym software", null, default);

        var finished = _progress.Published.Single(p => p.Stage == RunStage.Finished);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal(nameof(RunStatus.Failed), finished.Status);
        Assert.Contains("failed", finished.Detail);
    }

    [Fact]
    public async Task TaskCounts_StartAtZeroAndReachTheTotal()
    {
        PlannerReturns(ResearchThenWrite);

        await Build().RunAsync("Compare gym software", null, default);

        var planned = _progress.Published.Single(p => p.Stage == RunStage.Planned);
        var finished = _progress.Published.Single(p => p.Stage == RunStage.Finished);

        // The planning call is recorded as an execution but is not a plan task, so
        // counting it would report 1 of 2 done before any task had run.
        Assert.Equal(0, planned.CompletedTasks);
        Assert.Equal(2, planned.TotalTasks);
        Assert.Equal(2, finished.CompletedTasks);
        Assert.Equal(2, finished.TotalTasks);
    }

    [Fact]
    public async Task ReportsCarryTheRunId()
    {
        PlannerReturns(ResearchThenWrite);
        var runId = Guid.NewGuid();

        await Build().RunAsync("Compare gym software", runId, default);

        Assert.All(_progress.Published, p => Assert.Equal(runId, p.RunId));
    }

    [Fact]
    public async Task AReviewedPlan_ReportsTheReviewStage()
    {
        PlannerReturns("""
            { "id": "t1", "agent": "writer", "description": "Write it", "dependsOn": [] },
            { "id": "t2", "agent": "reviewer", "description": "Review it", "dependsOn": ["t1"] }
            """);
        Agent(AgentNames.Reviewer).Always(_ =>
            Agent(AgentNames.Reviewer).Success("VERDICT: APPROVED"));

        await Build().RunAsync("Write something", null, default);

        Assert.Contains(RunStage.Reviewing, _progress.Stages);
    }

    [Fact]
    public async Task AnUnreviewedPlan_DoesNotReportAReviewStage()
    {
        PlannerReturns(ResearchThenWrite);

        await Build().RunAsync("Compare gym software", null, default);

        // Claiming a review happened when the plan had no reviewer would be the
        // dashboard inventing a step.
        Assert.DoesNotContain(RunStage.Reviewing, _progress.Stages);
    }

    [Fact]
    public async Task AFailingSink_DoesNotFailTheRun()
    {
        PlannerReturns(ResearchThenWrite);
        _progress.Throw = new InvalidOperationException("the database is unreachable");

        var result = await Build().RunAsync("Compare gym software", null, default);

        // A dashboard update that did not arrive must never fail the run it was
        // describing. This is the assertion that keeps progress cosmetic.
        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Equal(2, result.Executions.Count(e => e.TaskId != AgentOrchestrator.PlanningTaskId));
    }

    [Fact]
    public async Task NoSink_ChangesNothingAboutTheRun()
    {
        PlannerReturns(ResearchThenWrite);

        var result = await BuildWith(progress: null)
            .RunAsync("Compare gym software", null, default);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Empty(_progress.Published);
    }

    [Fact]
    public async Task ProgressNeverCarriesAnAgentsOutput()
    {
        PlannerReturns(ResearchThenWrite);
        Agent(AgentNames.Writer).Always(_ =>
            Agent(AgentNames.Writer).Success("THE DELIVERABLE ITSELF, which is long."));

        await Build().RunAsync("Compare gym software", null, default);

        // Progress is a notification, and the channel it travels on is lossy. Shipping a
        // deliverable through it would make a dropped message a lost result.
        Assert.All(
            _progress.Published,
            p => Assert.DoesNotContain("THE DELIVERABLE ITSELF", p.Detail ?? string.Empty));
    }
}
