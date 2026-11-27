using Agenvory.Application.Orchestration;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Agenvory.Infrastructure.Queue;
using Agenvory.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// The run repository against a real PostgreSQL.
/// </summary>
[Collection(PostgresCollection.Name)]
public class RunRepositoryTests : IAsyncLifetime
{
    private static readonly Guid OtherOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-0000000000ff");

    private readonly PostgresFixture _postgres;

    public RunRepositoryTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            await _postgres.ResetAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private RunRepository CreateRepository(AppDbContext context, Guid organizationId) =>
        new(context, new TestTenant(organizationId), NullLogger<RunRepository>.Instance);

    private static PostgresRunQueue CreateQueue(AppDbContext context, Guid organizationId) =>
        new(context, new TestTenant(organizationId), NullLogger<PostgresRunQueue>.Instance);

    /// <summary>Accepts a run the way the API does, so the row exists to be completed.</summary>
    private static Task EnqueueAsync(
        AppDbContext context, Guid organizationId, Guid runId, string userInput) =>
        CreateQueue(context, organizationId)
            .EnqueueAsync(runId, userInput, null, null, default);

    private static RunResult CompletedRun(Guid runId, params TaskExecution[] executions) =>
        new(
            RunId: runId,
            Status: RunStatus.Completed,
            Goal: "Compare gym management software",
            FinalOutput: "# The report",
            Executions: executions,
            InputTokens: 210,
            OutputTokens: 420,
            DurationMs: 41_200,
            ReviewIterations: 1,
            ReviewApproved: true,
            Plan: new TaskPlan("Compare gym management software",
            [
                new PlanTask("t1", "researcher", "Find vendors", []),
                new PlanTask("t2", "writer", "Write it up", ["t1"]),
            ]));

    private static TaskExecution Execution(
        string taskId,
        string agent,
        ExecutionStatus status = ExecutionStatus.Completed,
        int order = 1,
        string output = "output",
        int attempts = 1) =>
        new(taskId, agent, $"Do {taskId}", status, order, output,
            InputTokens: 50, OutputTokens: 100, Model: "claude-opus-5-5",
            DurationMs: 1200, Attempts: attempts);

    [SkippableFact]
    public async Task AnAcceptedRun_IsVisibleAsQueuedBeforeAnythingExecutes()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);

        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "Compare gym software");

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

        // Queued, not Running: the API accepts the work and a worker picks it up later.
        // Visible immediately either way, which is what makes polling possible.
        Assert.Equal(RunStatus.Queued, run.Status);
        Assert.Equal("Compare gym software", run.UserInput);
        Assert.Null(run.ClaimedAt);
        Assert.Null(run.StartedAt);
        Assert.Null(run.CompletedAt);
        Assert.Equal(0, run.AttemptCount);
    }

    [SkippableFact]
    public async Task AcceptingTheSameRunIdTwice_DoesNotCreateASecondRun()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);

        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "First");
        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "Second");

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);

        // A duplicate id must not violate the primary key, and must not overwrite the
        // original request either.
        Assert.Equal("First", (await reader.AgentRuns.SingleAsync(r => r.Id == runId)).UserInput);
    }

    [SkippableFact]
    public async Task CompleteAsync_PersistsTheRunItsPlanAndItsExecutions()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(context, Organization.DefaultOrganizationId);

        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "Compare gym software");
        await repository.CompleteAsync(
            CompletedRun(runId,
                Execution("plan", "planner", order: 1),
                Execution("t1", "researcher", order: 2),
                Execution("t2", "writer", order: 3)),
            estimatedCostUsd: 0.0088m,
            default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns
            .Include(r => r.Executions)
            .AsNoTracking()
            .SingleAsync(r => r.Id == runId);

        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal("# The report", run.FinalOutput);
        Assert.Equal(210, run.InputTokens);
        Assert.Equal(0.0088m, run.EstimatedCostUsd);
        Assert.True(run.ReviewApproved);
        Assert.Equal(1, run.ReviewIterations);
        Assert.NotNull(run.CompletedAt);

        // The plan is stored as JSONB so a run can be explained and drawn afterwards.
        Assert.NotNull(run.PlanJson);
        Assert.Contains("researcher", run.PlanJson);

        Assert.Equal(3, run.Executions.Count);
        Assert.Equal(
            ["plan", "t1", "t2"],
            run.Executions.OrderBy(e => e.ExecutionOrder).Select(e => e.TaskId).ToList());
    }

    [SkippableFact]
    public async Task CompleteAsync_KeepsOneRowPerTask_WhenATaskIsRevised()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(context, Organization.DefaultOrganizationId);

        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "Compare gym software");

        await repository.CompleteAsync(
            CompletedRun(runId, Execution("t1", "writer", output: "# Draft one")),
            0.001m, default);

        // The same run completing again with revised output, as the review loop produces.
        await repository.CompleteAsync(
            CompletedRun(runId, Execution("t1", "writer", output: "# Draft two", attempts: 2)),
            0.002m, default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var executions = await reader.AgentExecutions
            .AsNoTracking()
            .Where(e => e.AgentRunId == runId)
            .ToListAsync();

        // One row showing where the task ended up, not one row per attempt.
        var single = Assert.Single(executions);
        Assert.Equal("# Draft two", single.Output);
        Assert.Equal(2, single.Attempts);
    }

    [SkippableFact]
    public async Task CompleteAsync_RecordsAFailedRunWithItsReason()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(context, Organization.DefaultOrganizationId);

        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "Compare gym software");

        var failed = CompletedRun(runId, Execution("t1", "researcher", ExecutionStatus.Failed))
            with { Status = RunStatus.Failed, FailureReason = "Task 't1' (researcher) failed." };

        await repository.CompleteAsync(failed, null, default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("researcher", run.FailureReason);
        Assert.Null(run.EstimatedCostUsd);
    }

    [SkippableFact]
    public async Task CompleteAsync_RecoversWhenTheRunWasNeverStarted()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(context, Organization.DefaultOrganizationId);

        // No StartAsync: losing the record of a run that actually happened would be
        // worse than inserting it late.
        await repository.CompleteAsync(
            CompletedRun(runId, Execution("t1", "writer")), 0.001m, default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);

        Assert.True(await reader.AgentRuns.AnyAsync(r => r.Id == runId));
    }

    [SkippableFact]
    public async Task FindAsync_ReturnsTheRunWithItsExecutionsInOrder()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(context, Organization.DefaultOrganizationId);

        await EnqueueAsync(context, Organization.DefaultOrganizationId, runId, "Compare gym software");
        await repository.CompleteAsync(
            CompletedRun(runId,
                Execution("t2", "writer", order: 3),
                Execution("plan", "planner", order: 1),
                Execution("t1", "researcher", order: 2)),
            0.001m, default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var found = await CreateRepository(reader, Organization.DefaultOrganizationId)
            .FindAsync(runId, default);

        Assert.NotNull(found);
        Assert.Equal(
            ["plan", "t1", "t2"],
            found!.Executions.Select(e => e.TaskId).ToList());
    }

    [SkippableFact]
    public async Task ListRecentAsync_ReturnsNewestFirst_AndRespectsTheLimit()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(context, Organization.DefaultOrganizationId);

        for (var i = 0; i < 3; i++)
        {
            await EnqueueAsync(context, Organization.DefaultOrganizationId, Guid.NewGuid(), $"Request {i}");
            await Task.Delay(10);
        }

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var recent = await CreateRepository(reader, Organization.DefaultOrganizationId)
            .ListRecentAsync(2, default);

        Assert.Equal(2, recent.Count);
        Assert.Equal("Request 2", recent[0].UserInput);
    }

    // ---------- tenant isolation ----------

    [SkippableFact]
    public async Task AnotherOrganization_CannotSeeThisOrganizationsRun()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Other organization");

        var runId = Guid.NewGuid();

        await using var writer = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await EnqueueAsync(writer, Organization.DefaultOrganizationId, runId, "Confidential request");

        await using var intruder = _postgres.CreateContext(OtherOrganizationId);
        var repository = CreateRepository(intruder, OtherOrganizationId);

        // The query filter lives in the data layer, so a lookup by primary key from
        // another tenant finds nothing — no controller check required.
        Assert.Null(await repository.FindAsync(runId, default));
        Assert.Empty(await repository.ListRecentAsync(50, default));
        Assert.Empty(await repository.ListExecutionsAsync(runId, default));
    }

    [SkippableFact]
    public async Task AnotherOrganization_CannotSeeThisOrganizationsExecutions()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Other organization");

        var runId = Guid.NewGuid();

        await using var writer = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var repository = CreateRepository(writer, Organization.DefaultOrganizationId);
        await EnqueueAsync(writer, Organization.DefaultOrganizationId, runId, "Confidential request");
        await repository.CompleteAsync(
            CompletedRun(runId, Execution("t1", "writer", output: "Confidential output")),
            0.001m, default);

        await using var intruder = _postgres.CreateContext(OtherOrganizationId);

        Assert.Empty(await intruder.AgentExecutions.AsNoTracking().ToListAsync());
        Assert.False(
            await intruder.AgentExecutions.AnyAsync(e => e.Output == "Confidential output"));
    }

    private sealed class TestTenant(Guid organizationId) : Application.Interfaces.ITenantContext
    {
        public Guid OrganizationId { get; } = organizationId;
    }
}
