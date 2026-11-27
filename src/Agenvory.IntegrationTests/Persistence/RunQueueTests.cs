using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Agenvory.Infrastructure.Queue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// The durable queue against a real PostgreSQL.
/// </summary>
/// <remarks>
/// These cannot be faked usefully. The claim depends on
/// <c>FOR UPDATE SKIP LOCKED</c> and the recovery on server-side interval arithmetic;
/// an in-memory stand-in would test a different algorithm and prove nothing about the
/// one that runs.
/// </remarks>
[Collection(PostgresCollection.Name)]
public class RunQueueTests : IAsyncLifetime
{
    private static readonly Guid OtherOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-0000000000fd");

    private readonly PostgresFixture _postgres;

    public RunQueueTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            await _postgres.ResetAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private PostgresRunQueue CreateQueue(AppDbContext context, Guid? organizationId = null) =>
        new(
            context,
            new TestTenant(organizationId ?? Organization.DefaultOrganizationId),
            NullLogger<PostgresRunQueue>.Instance);

    private PostgresRunDispatcher CreateDispatcher(WorkerOptions? options = null) =>
        new(
            NpgsqlDataSource.Create(_postgres.ConnectionString!),
            Options.Create(options ?? new WorkerOptions()),
            NullLogger<PostgresRunDispatcher>.Instance);

    private async Task<Guid> EnqueueAsync(string input = "Compare gym software", Guid? organizationId = null)
    {
        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(
            organizationId ?? Organization.DefaultOrganizationId);

        await CreateQueue(context, organizationId)
            .EnqueueAsync(runId, input, null, null, default);

        return runId;
    }

    // ---------- accepting ----------

    [SkippableFact]
    public async Task EnqueueAsync_AcceptsARunAsQueued()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);

        var result = await CreateQueue(context)
            .EnqueueAsync(runId, "Compare gym software", null, null, default);

        Assert.False(result.AlreadyQueued);
        Assert.Equal(RunStatus.Queued, result.Status);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

        Assert.Equal(RunStatus.Queued, run.Status);
        Assert.Equal(0, run.AttemptCount);
        Assert.False(run.CancelRequested);
    }

    [SkippableFact]
    public async Task EnqueueAsync_IsIdempotentOnTheRunId()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = Guid.NewGuid();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var queue = CreateQueue(context);

        await queue.EnqueueAsync(runId, "First", null, null, default);
        var second = await queue.EnqueueAsync(runId, "Second", null, null, default);

        // A client retrying a timed-out POST must not start the same work twice.
        Assert.True(second.AlreadyQueued);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        Assert.Equal(1, await reader.AgentRuns.CountAsync(r => r.Id == runId));
        Assert.Equal("First", (await reader.AgentRuns.SingleAsync(r => r.Id == runId)).UserInput);
    }

    // ---------- claiming ----------

    [SkippableFact]
    public async Task ClaimNextAsync_TakesTheOldestQueuedRunAndMarksItRunning()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var first = await EnqueueAsync("First");
        await Task.Delay(20);
        await EnqueueAsync("Second");

        var claimed = await CreateDispatcher().ClaimNextAsync("worker-1", default);

        Assert.NotNull(claimed);
        Assert.Equal(first, claimed!.RunId);
        Assert.Equal("First", claimed.UserInput);
        Assert.Equal(1, claimed.Attempt);
        Assert.Equal(Organization.DefaultOrganizationId, claimed.OrganizationId);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == first);

        Assert.Equal(RunStatus.Running, run.Status);
        Assert.Equal("worker-1", run.ClaimedBy);
        Assert.NotNull(run.ClaimedAt);
        Assert.NotNull(run.StartedAt);
    }

    [SkippableFact]
    public async Task ClaimNextAsync_ReturnsNullWhenTheQueueIsEmpty()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        Assert.Null(await CreateDispatcher().ClaimNextAsync("worker-1", default));
    }

    [SkippableFact]
    public async Task ConcurrentClaims_NeverHandTwoWorkersTheSameRun()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        for (var i = 0; i < 4; i++)
        {
            await EnqueueAsync($"Request {i}");
        }

        // This is what FOR UPDATE SKIP LOCKED is for: each claim skips the rows another
        // has locked rather than blocking on them or racing for the same one.
        var claims = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(worker =>
                CreateDispatcher().ClaimNextAsync($"worker-{worker}", default)));

        var runIds = claims.Where(claim => claim is not null).Select(claim => claim!.RunId).ToList();

        Assert.Equal(4, runIds.Count);
        Assert.Equal(4, runIds.Distinct().Count());
    }

    [SkippableFact]
    public async Task ClaimNextAsync_ReachesEveryOrganization()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Other organization");

        var theirs = await EnqueueAsync("Their request", OtherOrganizationId);

        // One worker serves every tenant, so the claim is deliberately not
        // tenant-filtered — but it reports which organization the run belongs to so
        // execution can be scoped to it.
        var claimed = await CreateDispatcher().ClaimNextAsync("worker-1", default);

        Assert.NotNull(claimed);
        Assert.Equal(theirs, claimed!.RunId);
        Assert.Equal(OtherOrganizationId, claimed.OrganizationId);
    }

    [SkippableFact]
    public async Task ClaimNextAsync_SkipsARunThatHasBeenCancelled()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await CreateQueue(context).RequestCancellationAsync(runId, default);

        Assert.Null(await CreateDispatcher().ClaimNextAsync("worker-1", default));
    }

    // ---------- recovery ----------

    [SkippableFact]
    public async Task RecoverAbandonedAsync_ReturnsAnExpiredClaimToTheQueue()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();

        // A claim is a timestamp, not a lock, so a worker that is killed leaves a row
        // marked Running that nothing will ever finish. Backdating the claim is how a
        // dead worker looks from here.
        var dispatcher = CreateDispatcher(new WorkerOptions { LeaseSeconds = 60 });
        await dispatcher.ClaimNextAsync("worker-that-died", default);
        await BackdateClaimAsync(runId, TimeSpan.FromMinutes(5));

        var recovered = await dispatcher.RecoverAbandonedAsync(default);

        Assert.Equal(1, recovered);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

        Assert.Equal(RunStatus.Queued, run.Status);
        Assert.Null(run.ClaimedAt);
        Assert.Null(run.ClaimedBy);

        // The attempt is remembered, which is what bounds the retrying.
        Assert.Equal(1, run.AttemptCount);
    }

    [SkippableFact]
    public async Task RecoverAbandonedAsync_LeavesAHealthyClaimAlone()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await EnqueueAsync();

        var dispatcher = CreateDispatcher(new WorkerOptions { LeaseSeconds = 3_600 });
        await dispatcher.ClaimNextAsync("worker-1", default);

        // Reclaiming a run that is still working would execute the same request twice.
        Assert.Equal(0, await dispatcher.RecoverAbandonedAsync(default));
    }

    [SkippableFact]
    public async Task RecoverAbandonedAsync_FailsARunThatHasUsedUpItsAttempts()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();
        var dispatcher = CreateDispatcher(new WorkerOptions { LeaseSeconds = 60, MaxAttempts = 2 });

        // Two attempts, each abandoned.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await dispatcher.ClaimNextAsync($"worker-{attempt}", default);
            await BackdateClaimAsync(runId, TimeSpan.FromMinutes(5));
            await dispatcher.RecoverAbandonedAsync(default);
        }

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

        // Recovery exists for a worker that died, but a run that kills its worker every
        // time must not be retried forever — it ends as a visible failure.
        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("Abandoned after", run.FailureReason);
        Assert.NotNull(run.CompletedAt);
    }

    [SkippableFact]
    public async Task ClaimNextAsync_WillNotClaimARunPastItsAttemptLimit()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();
        var dispatcher = CreateDispatcher(new WorkerOptions { LeaseSeconds = 60, MaxAttempts = 1 });

        await dispatcher.ClaimNextAsync("worker-1", default);
        await BackdateClaimAsync(runId, TimeSpan.FromMinutes(5));

        // Requeued only while attempts remain; with one allowed it is failed instead.
        await dispatcher.RecoverAbandonedAsync(default);

        Assert.Null(await dispatcher.ClaimNextAsync("worker-2", default));
    }

    // ---------- cancelling ----------

    [SkippableFact]
    public async Task RequestCancellationAsync_CancelsAQueuedRunOutright()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var outcome = await CreateQueue(context).RequestCancellationAsync(runId, default);

        Assert.Equal(CancelOutcome.CancelledImmediately, outcome);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var run = await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId);

        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.NotNull(run.CompletedAt);
    }

    [SkippableFact]
    public async Task RequestCancellationAsync_FlagsARunningRunForItsWorker()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();
        await CreateDispatcher().ClaimNextAsync("worker-1", default);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var queue = CreateQueue(context);

        var outcome = await queue.RequestCancellationAsync(runId, default);

        // Only the worker holding it can stop it, so the request is recorded and the
        // run keeps running until it notices.
        Assert.Equal(CancelOutcome.CancellationRequested, outcome);
        Assert.True(await queue.IsCancellationRequestedAsync(runId, default));

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        Assert.Equal(
            RunStatus.Running,
            (await reader.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId)).Status);
    }

    [SkippableFact]
    public async Task RequestCancellationAsync_ReportsARunThatHasAlreadyFinished()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        var runId = await EnqueueAsync();

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var queue = CreateQueue(context);

        await queue.SettleAsync(runId, RunStatus.Completed, "done", default);

        Assert.Equal(
            CancelOutcome.AlreadyFinished,
            await queue.RequestCancellationAsync(runId, default));
    }

    [SkippableFact]
    public async Task RequestCancellationAsync_CannotReachAnotherOrganizationsRun()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Other organization");

        var mine = await EnqueueAsync();

        await using var intruder = _postgres.CreateContext(OtherOrganizationId);

        // The tenant filter applies here, unlike the worker's claim.
        Assert.Equal(
            CancelOutcome.NotFound,
            await CreateQueue(intruder, OtherOrganizationId)
                .RequestCancellationAsync(mine, default));
    }

    /// <summary>Makes a claim look older than it is, so the lease can be tested in a test.</summary>
    private async Task BackdateClaimAsync(Guid runId, TimeSpan age)
    {
        await using var connection = new NpgsqlConnection(_postgres.ConnectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "UPDATE agent_runs SET claimed_at = now() - make_interval(secs => @age) WHERE id = @id",
            connection);

        command.Parameters.AddWithValue("age", age.TotalSeconds);
        command.Parameters.AddWithValue("id", runId);

        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestTenant(Guid organizationId) : ITenantContext
    {
        public Guid OrganizationId { get; } = organizationId;
    }
}
