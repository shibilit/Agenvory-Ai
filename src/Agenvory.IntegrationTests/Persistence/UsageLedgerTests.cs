using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Infrastructure.AI;
using Agenvory.Infrastructure.Persistence;
using Agenvory.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// The usage ledger and its aggregation, against a real PostgreSQL. The null-cost rule
/// is the point of several of these: a wrong total is worse than no total.
/// </summary>
[Collection(PostgresCollection.Name)]
public class UsageLedgerTests : IAsyncLifetime
{
    private static readonly Guid OtherOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-0000000000fe");

    private readonly PostgresFixture _postgres;

    public UsageLedgerTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            await _postgres.ResetAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private DatabaseUsageTracker CreateTracker(AppDbContext context, Guid organizationId) =>
        new(context, new TestTenant(organizationId), NullLogger<DatabaseUsageTracker>.Instance);

    private static UsageEntry Entry(
        string model = "claude-opus-5-5",
        int inputTokens = 100,
        int outputTokens = 200,
        decimal? cost = 0.0044m,
        bool success = true,
        Guid? runId = null) =>
        new(
            Model: model,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            Duration: TimeSpan.FromSeconds(2),
            Success: success,
            RunId: runId,
            AgentName: "researcher",
            EstimatedCostUsd: cost,
            StopReason: success ? "end_turn" : null,
            FailureReason: success ? null : "declined");

    [SkippableFact]
    public async Task RecordAsync_WritesTheCallToTheLedger()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await CreateTracker(context, Organization.DefaultOrganizationId)
            .RecordAsync(Entry(), default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var row = await reader.UsageRecords.AsNoTracking().SingleAsync();

        Assert.Equal("claude-opus-5-5", row.Model);
        Assert.Equal("researcher", row.AgentName);
        Assert.Equal(100, row.InputTokens);
        Assert.Equal(200, row.OutputTokens);
        Assert.Equal(0.0044m, row.EstimatedCostUsd);
        Assert.True(row.Success);
        Assert.Equal(2000, row.DurationMs);
    }

    [SkippableFact]
    public async Task RecordAsync_AcceptsACallThatBelongsToNoPersistedRun()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        // The single-completion endpoint and the agent playground produce usage with a
        // run id that was never written to agent_runs. A hard foreign key here would
        // reject the write, and since a failed usage write is swallowed so it cannot
        // break the user's request, the result would be silently lost billing data.
        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await CreateTracker(context, Organization.DefaultOrganizationId)
            .RecordAsync(Entry(runId: Guid.NewGuid()), default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);

        Assert.Equal(1, await reader.UsageRecords.CountAsync());
    }

    [SkippableFact]
    public async Task RecordAsync_StoresAnUnpricedCallAsNullCost_NotZero()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await CreateTracker(context, Organization.DefaultOrganizationId)
            .RecordAsync(Entry(model: "some-future-model", cost: null), default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var row = await reader.UsageRecords.AsNoTracking().SingleAsync();

        // Null means "not calculated". Zero would claim the call was free.
        Assert.Null(row.EstimatedCostUsd);
    }

    [SkippableFact]
    public async Task GetSummaryAsync_TotalsTokensAndCostPerModel()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var tracker = CreateTracker(context, Organization.DefaultOrganizationId);

        await tracker.RecordAsync(Entry(), default);
        await tracker.RecordAsync(Entry(), default);
        await tracker.RecordAsync(
            Entry(model: "claude-sonnet-5-5", inputTokens: 50, outputTokens: 50, cost: 0.0006m),
            default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var summary = await new UsageRepository(reader).GetSummaryAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), default);

        Assert.Equal(3, summary.Calls);
        Assert.Equal(0, summary.FailedCalls);
        Assert.Equal(250, summary.InputTokens);
        Assert.Equal(450, summary.OutputTokens);
        Assert.Equal(700, summary.TotalTokens);
        Assert.Equal(0.0094m, summary.EstimatedCostUsd);

        Assert.Equal(2, summary.ByModel.Count);
        var opus = summary.ByModel.Single(m => m.Model == "claude-opus-5-5");
        Assert.Equal(2, opus.Calls);
        Assert.Equal(0.0088m, opus.EstimatedCostUsd);
    }

    [SkippableFact]
    public async Task GetSummaryAsync_ReturnsNullCost_WhenAnyCallIsUnpriced()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var tracker = CreateTracker(context, Organization.DefaultOrganizationId);

        await tracker.RecordAsync(Entry(), default);
        await tracker.RecordAsync(Entry(model: "some-future-model", cost: null), default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var summary = await new UsageRepository(reader).GetSummaryAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), default);

        // A partial sum presented as the total would understate the bill.
        Assert.Null(summary.EstimatedCostUsd);

        // The priced model still reports its own cost; only the unpriced one is null.
        Assert.Equal(0.0044m, summary.ByModel.Single(m => m.Model == "claude-opus-5-5").EstimatedCostUsd);
        Assert.Null(summary.ByModel.Single(m => m.Model == "some-future-model").EstimatedCostUsd);
    }

    [SkippableFact]
    public async Task GetSummaryAsync_CountsFailedCalls()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var tracker = CreateTracker(context, Organization.DefaultOrganizationId);

        await tracker.RecordAsync(Entry(), default);
        await tracker.RecordAsync(Entry(success: false, cost: null), default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var summary = await new UsageRepository(reader).GetSummaryAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), default);

        // A failed call is still billed for the tokens it used, so it stays in the
        // ledger and is counted separately rather than dropped.
        Assert.Equal(2, summary.Calls);
        Assert.Equal(1, summary.FailedCalls);
    }

    [SkippableFact]
    public async Task GetSummaryAsync_ExcludesCallsOutsideTheWindow()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await CreateTracker(context, Organization.DefaultOrganizationId)
            .RecordAsync(Entry(), default);

        await using var reader = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var summary = await new UsageRepository(reader).GetSummaryAsync(
            DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-9), default);

        Assert.Equal(0, summary.Calls);
        Assert.Empty(summary.ByModel);
    }

    [SkippableFact]
    public async Task UsageIsScopedToItsOrganization()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Other organization");

        await using var mine = _postgres.CreateContext(Organization.DefaultOrganizationId);
        await CreateTracker(mine, Organization.DefaultOrganizationId).RecordAsync(Entry(), default);

        await using var theirs = _postgres.CreateContext(OtherOrganizationId);
        var summary = await new UsageRepository(theirs).GetSummaryAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1), default);

        // One tenant must never see another's spend.
        Assert.Equal(0, summary.Calls);
        Assert.Empty(summary.ByModel);
    }

    private sealed class TestTenant(Guid organizationId) : ITenantContext
    {
        public Guid OrganizationId { get; } = organizationId;
    }
}
