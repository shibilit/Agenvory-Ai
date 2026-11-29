using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Approvals;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// The approvals queue against a real PostgreSQL.
/// </summary>
/// <remarks>
/// What these pin down is that the queue is an honest record: the request carries the
/// input that was asked for, a decision is attributed and timestamped, the same request
/// cannot be answered twice, and nothing crosses an organization boundary. What they do
/// **not** pin down is anything executing on approval, because nothing does — see
/// <see cref="IApprovalService"/>.
/// </remarks>
[Collection(PostgresCollection.Name)]
public class ApprovalQueueTests : IAsyncLifetime
{
    private static readonly Guid OtherOrganizationId =
        Guid.Parse("00000000-0000-0000-0000-0000000000fc");

    private readonly PostgresFixture _postgres;

    public ApprovalQueueTests(PostgresFixture postgres) => _postgres = postgres;

    public async Task InitializeAsync()
    {
        if (_postgres.Available)
        {
            await _postgres.ResetAsync();
            await _postgres.EnsureOrganizationAsync(OtherOrganizationId, "Another tenant");
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static EfApprovalService Service(AppDbContext context, Guid organizationId) =>
        new(context, new TestTenant(organizationId), NullLogger<EfApprovalService>.Instance);

    /// <summary>
    /// Approvals hang off a run by a real foreign key, so one has to exist first.
    /// </summary>
    private static async Task<Guid> CreateRunAsync(AppDbContext context, Guid organizationId)
    {
        var run = new AgentRun
        {
            OrganizationId = organizationId,
            UserInput = "Send the supplier a renewal notice.",
            Status = RunStatus.Running,
        };

        context.AgentRuns.Add(run);
        await context.SaveChangesAsync();

        return run.Id;
    }

    private static NewApprovalRequest Request(Guid runId) => new(
        RunId: runId,
        ToolName: "send_email",
        AgentName: "automation",
        ActionDescription: "Sends an email on the organization's behalf.",
        ActionPayload: """{"to":"supplier@example.com","subject":"Renewal"}""");

    [SkippableFact]
    public async Task ARefusedAction_IsRecordedAsPendingWithItsInput()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(context, Organization.DefaultOrganizationId);
        var runId = await CreateRunAsync(context, Organization.DefaultOrganizationId);

        var approval = await service.RequestAsync(Request(runId), default);

        Assert.NotNull(approval);
        Assert.Equal(ApprovalStatus.Pending, approval.Status);
        Assert.Equal(runId, approval.RunId);
        // The input, not a summary of it. Someone deciding whether this should have
        // been allowed needs to see what was actually requested.
        Assert.Contains("supplier@example.com", approval.ActionPayload);
        // Who asked matters: the same request from a different agent is a different
        // decision.
        Assert.Contains("automation", approval.ActionDescription);
    }

    [SkippableFact]
    public async Task ApprovingRecordsWhoDecidedAndWhen()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(context, Organization.DefaultOrganizationId);
        var runId = await CreateRunAsync(context, Organization.DefaultOrganizationId);
        var approval = await service.RequestAsync(Request(runId), default);

        var decider = Guid.NewGuid();
        var decided = await service.DecideAsync(
            approval!.Id, approved: true, decider, "Checked with the supplier.", default);

        Assert.NotNull(decided);
        Assert.Equal(ApprovalStatus.Approved, decided.Status);
        Assert.Equal(decider, decided.DecidedBy);
        Assert.NotNull(decided.DecidedAt);
        Assert.Equal("Checked with the supplier.", decided.DecisionNote);
    }

    [SkippableFact]
    public async Task RejectingKeepsTheReason()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(context, Organization.DefaultOrganizationId);
        var runId = await CreateRunAsync(context, Organization.DefaultOrganizationId);
        var approval = await service.RequestAsync(Request(runId), default);

        var decided = await service.DecideAsync(
            approval!.Id, approved: false, Guid.NewGuid(), "Wrong supplier.", default);

        Assert.Equal(ApprovalStatus.Rejected, decided!.Status);
        // The reason is the point of a rejection: the next person to look needs to know
        // it was considered and why, not just that it did not happen.
        Assert.Equal("Wrong supplier.", decided.DecisionNote);
    }

    [SkippableFact]
    public async Task TheSameRequest_CannotBeAnsweredTwice()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(context, Organization.DefaultOrganizationId);
        var runId = await CreateRunAsync(context, Organization.DefaultOrganizationId);
        var approval = await service.RequestAsync(Request(runId), default);

        Assert.NotNull(
            await service.DecideAsync(approval!.Id, true, Guid.NewGuid(), null, default));

        // Two operators answering at once would otherwise both load it and the second
        // would silently overwrite the first. The loser gets nothing back.
        Assert.Null(
            await service.DecideAsync(approval.Id, false, Guid.NewGuid(), "No", default));

        var stored = await service.FindAsync(approval.Id, default);
        Assert.Equal(ApprovalStatus.Approved, stored!.Status);
    }

    [SkippableFact]
    public async Task TheQueue_CanBeFilteredByStatus()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(context, Organization.DefaultOrganizationId);
        var runId = await CreateRunAsync(context, Organization.DefaultOrganizationId);

        var first = await service.RequestAsync(Request(runId), default);
        await service.RequestAsync(Request(runId), default);
        await service.DecideAsync(first!.Id, true, Guid.NewGuid(), null, default);

        Assert.Single(await service.ListAsync(ApprovalStatus.Approved, 50, default));
        Assert.Single(await service.ListAsync(ApprovalStatus.Pending, 50, default));
        // No filter means every status — the audit view, not just the inbox.
        Assert.Equal(2, (await service.ListAsync(null, 50, default)).Count);
    }

    [SkippableFact]
    public async Task OneOrganizationCannotSeeOrAnswerAnothersRequests()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var theirs = _postgres.CreateContext(OtherOrganizationId);
        var theirRunId = await CreateRunAsync(theirs, OtherOrganizationId);
        var theirApproval = await Service(theirs, OtherOrganizationId)
            .RequestAsync(Request(theirRunId), default);

        await using var ours = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(ours, Organization.DefaultOrganizationId);

        Assert.Empty(await service.ListAsync(null, 50, default));
        Assert.Null(await service.FindAsync(theirApproval!.Id, default));
        // Not merely invisible — unanswerable. A decision is an action on someone
        // else's data, and reading being filtered does not by itself stop a write.
        Assert.Null(
            await service.DecideAsync(theirApproval.Id, true, Guid.NewGuid(), null, default));

        await using var checking = _postgres.CreateContext(OtherOrganizationId);
        var stillPending = await Service(checking, OtherOrganizationId)
            .FindAsync(theirApproval.Id, default);

        Assert.Equal(ApprovalStatus.Pending, stillPending!.Status);
    }

    [SkippableFact]
    public async Task DeletingARun_TakesItsApprovalsWithIt()
    {
        Skip.IfNot(_postgres.Available, _postgres.SkipReason);

        await using var context = _postgres.CreateContext(Organization.DefaultOrganizationId);
        var service = Service(context, Organization.DefaultOrganizationId);
        var runId = await CreateRunAsync(context, Organization.DefaultOrganizationId);
        var approval = await service.RequestAsync(Request(runId), default);

        await context.Database.ExecuteSqlRawAsync(
            "DELETE FROM agent_runs WHERE id = {0}", runId);

        // An approval request for a run that no longer exists is not a decision anyone
        // can make.
        Assert.Null(await service.FindAsync(approval!.Id, default));
    }

    private sealed class TestTenant(Guid organizationId) : ITenantContext
    {
        public Guid OrganizationId { get; } = organizationId;
    }
}
