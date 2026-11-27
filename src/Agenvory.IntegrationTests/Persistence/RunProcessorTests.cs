using Agenvory.Application;
using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure;
using Agenvory.Infrastructure.Queue;
using Agenvory.IntegrationTests.Fakes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// The whole background path, end to end: a run is accepted, a worker claims it, the
/// orchestrator executes it, and the result lands in the database.
/// </summary>
/// <remarks>
/// Composed the way the Worker host composes itself — the real queue, the real
/// orchestrator, the real agents, the real repository, against a real PostgreSQL — with
/// only the model call faked. The processor is driven directly rather than through the
/// hosted service, so nothing waits on a poll interval.
/// </remarks>
[Collection(PostgresCollection.Name)]
public class RunProcessorTests : IAsyncLifetime
{
    private static readonly Guid OtherOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-0000000000fc");

    private const string Plan = """
        {
          "goal": "Compare gym management software",
          "tasks": [
            { "id": "t1", "agent": "researcher", "description": "Find five vendors", "dependsOn": [] },
            { "id": "t2", "agent": "writer", "description": "Write the report", "dependsOn": ["t1"] }
          ]
        }
        """;

    private readonly PostgresFixture _postgres;
    private readonly FakeAIProvider _provider = new();

    private ServiceProvider? _services;

    public RunProcessorTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (!_postgres.Available)
        {
            return;
        }

        await _postgres.ResetAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = _postgres.ConnectionString,
                ["Claude:ApiKey"] = "sk-ant-test-key-not-real",
                ["Mcp:Enabled"] = "false",
                // One second, so cooperative cancellation can be observed in a test.
                ["Worker:CancellationPollSeconds"] = "1",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgenvoryApplication(configuration);
        services.AddAgenvoryInfrastructure(configuration);

        // Only the model is faked. Everything else is the real thing.
        services.RemoveAll<IAIProvider>();
        services.AddSingleton<IAIProvider>(_provider);

        // A worker resolves its tenant per claimed run rather than from configuration.
        services.RemoveAll<ITenantContext>();
        services.AddScoped<ITenantContext, WorkerTenantContext>();

        _services = services.BuildServiceProvider();

        ScriptPlanner();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }
    }

    private void ScriptPlanner() =>
        _provider.RespondWith = request => new AIResponse(
            request.AgentName switch
            {
                "planner" => Plan,
                "writer" => "# Gym software comparison",
                _ => $"Output from {request.AgentName}.",
            },
            50, 100, "claude-opus-5-5", StopReason: "end_turn");

    /// <remarks>
    /// Note what these tests do not assert: the usage ledger. Usage is recorded by
    /// <c>ClaudeProvider</c>, which is exactly what the fake replaces, so with the fake
    /// in place nothing writes it and asserting on it would only prove the fake is a
    /// fake. The ledger is covered directly in <c>UsageLedgerTests</c>.
    /// </remarks>
    private RunProcessor Processor => _services!.GetRequiredService<RunProcessor>();

    /// <summary>Accepts a run the way the API does, in the given tenant's scope.</summary>
    private async Task<Guid> AcceptAsync(
        string message = "Compare gym management software",
        Guid? organizationId = null)
    {
        var runId = Guid.NewGuid();

        await using var scope = _services!.CreateAsyncScope();

        ((WorkerTenantContext)scope.ServiceProvider.GetRequiredService<ITenantContext>())
            .SetOrganization(organizationId ?? Organization.DefaultOrganizationId);

        await scope.ServiceProvider.GetRequiredService<IRunQueue>()
            .EnqueueAsync(runId, message, null, null, default);

        return runId;
    }

    private async Task<AgentRun> ReadRunAsync(Guid runId, Guid? organizationId = null)
    {
        await using var context = _postgres.CreateContext(
            organizationId ?? Organization.DefaultOrganizationId);

        return await context.AgentRuns
            .Include(run => run.Executions)
            .AsNoTracking()
            .SingleAsync(run => run.Id == runId);
    }

    [SkippableFact]
    public async Task ProcessNextAsync_ReportsNothingToDoWhenTheQueueIsEmpty()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        Assert.False(await Processor.ProcessNextAsync("worker-1", default));
    }

    [SkippableFact]
    public async Task ProcessNextAsync_ExecutesAnAcceptedRunAndPersistsTheResult()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await AcceptAsync();

        Assert.True(await Processor.ProcessNextAsync("worker-1", default));

        var run = await ReadRunAsync(runId);

        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal("# Gym software comparison", run.FinalOutput);
        Assert.Equal("Compare gym management software", run.UserInput);
        Assert.NotNull(run.CompletedAt);
        Assert.NotNull(run.StartedAt);
        Assert.Equal(1, run.AttemptCount);

        // Planning plus the two plan tasks.
        Assert.Equal(
            ["plan", "t1", "t2"],
            run.Executions.OrderBy(e => e.ExecutionOrder).Select(e => e.TaskId).ToList());
    }

    [SkippableFact]
    public async Task ProcessNextAsync_RecordsTokensAndCost()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await AcceptAsync();
        await Processor.ProcessNextAsync("worker-1", default);

        var run = await ReadRunAsync(runId);

        // Three model calls at 50 in / 100 out.
        Assert.Equal(150, run.InputTokens);
        Assert.Equal(300, run.OutputTokens);
        Assert.Equal(0.00660000m, run.EstimatedCostUsd);
    }

    [SkippableFact]
    public async Task ProcessNextAsync_ExecutesTheRunInItsOwnTenant()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Other organization");

        var runId = await AcceptAsync(organizationId: OtherOrganizationId);

        await Processor.ProcessNextAsync("worker-1", default);

        // The worker claims across tenants but must write back into the run's own.
        var run = await ReadRunAsync(runId, OtherOrganizationId);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal(OtherOrganizationId, run.OrganizationId);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        Assert.False(await context.AgentRuns.AnyAsync(candidate => candidate.Id == runId));

        // And the usage it produced belongs to that tenant too, not the default one.
        Assert.Empty(await context.UsageRecords.AsNoTracking().ToListAsync());
    }

    [SkippableFact]
    public async Task ProcessNextAsync_RecordsAFailedRunRatherThanLeavingItRunning()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        // An unusable plan is a run-level failure the orchestrator reports.
        _provider.RespondWith = _ => new AIResponse(
            "I will not produce a plan.", 50, 100, "claude-opus-5-5", StopReason: "end_turn");

        var runId = await AcceptAsync();
        await Processor.ProcessNextAsync("worker-1", default);

        var run = await ReadRunAsync(runId);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("no JSON object", run.FailureReason);
        Assert.NotNull(run.CompletedAt);
    }

    [SkippableFact]
    public async Task ProcessNextAsync_RequeuesARunWhoseExecutionThrewUnexpectedly()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        // The orchestrator returns failures rather than throwing, so this is the
        // unforeseen case. The run must not be left Running: the lease would reclaim it
        // and repeat the crash without the attempt ever being counted as spent.
        _provider.ThrowOnCall = new InvalidOperationException("something unforeseen");

        var runId = await AcceptAsync();
        await Processor.ProcessNextAsync("worker-1", default);

        var run = await ReadRunAsync(runId);

        Assert.Equal(RunStatus.Queued, run.Status);
        Assert.Equal(1, run.AttemptCount);
        Assert.Contains("will be retried", run.FailureReason);
    }

    [SkippableFact]
    public async Task ProcessNextAsync_CancelsARunWhenCancellationIsRequestedMidFlight()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await AcceptAsync();

        // Requested from inside the first model call, so the claim has already happened
        // and the run is genuinely in flight. The delay gives the processor's poll time
        // to notice.
        _provider.Delay = TimeSpan.FromSeconds(6);
        _provider.BeforeCall = _ =>
        {
            _provider.BeforeCall = null;

            using var scope = _services!.CreateScope();

            ((WorkerTenantContext)scope.ServiceProvider.GetRequiredService<ITenantContext>())
                .SetOrganization(Organization.DefaultOrganizationId);

            scope.ServiceProvider.GetRequiredService<IRunQueue>()
                .RequestCancellationAsync(runId, default)
                .GetAwaiter()
                .GetResult();
        };

        await Processor.ProcessNextAsync("worker-1", default);

        var run = await ReadRunAsync(runId);

        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.Contains("Cancelled while running", run.FailureReason);
    }

    [SkippableFact]
    public async Task ProcessNextAsync_TakesTheOldestRunFirst()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var first = await AcceptAsync("First request");
        await Task.Delay(20);
        var second = await AcceptAsync("Second request");

        await Processor.ProcessNextAsync("worker-1", default);

        Assert.Equal(RunStatus.Completed, (await ReadRunAsync(first)).Status);
        Assert.Equal(RunStatus.Queued, (await ReadRunAsync(second)).Status);
    }

    [SkippableFact]
    public async Task ProcessingTwice_DrainsTheQueue()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await AcceptAsync("First request");
        await AcceptAsync("Second request");

        Assert.True(await Processor.ProcessNextAsync("worker-1", default));
        Assert.True(await Processor.ProcessNextAsync("worker-1", default));
        Assert.False(await Processor.ProcessNextAsync("worker-1", default));
    }
}
