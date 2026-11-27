using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Agenvory.Infrastructure.Queue;

/// <inheritdoc cref="IRunQueue"/>
public sealed class PostgresRunQueue : IRunQueue
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly ILogger<PostgresRunQueue> _logger;

    public PostgresRunQueue(
        AppDbContext context,
        ITenantContext tenant,
        ILogger<PostgresRunQueue> logger)
    {
        _context = context;
        _tenant = tenant;
        _logger = logger;
    }

    public async Task<EnqueueResult> EnqueueAsync(
        Guid runId,
        string userInput,
        Guid? conversationId,
        Guid? userId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userInput);

        // Fast path: this tenant already has it.
        var existing = await _context.AgentRuns
            .AsNoTracking()
            .Where(run => run.Id == runId)
            .Select(run => new { run.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            _logger.LogInformation(
                "Run {RunId} was already queued; not accepting it again.", runId);

            return new EnqueueResult(runId, existing.Status, AlreadyQueued: true);
        }

        _context.AgentRuns.Add(new AgentRun
        {
            Id = runId,
            OrganizationId = _tenant.OrganizationId,
            ConversationId = conversationId,
            UserId = userId,
            UserInput = userInput,
            Status = RunStatus.Queued,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Two requests raced on the same id, or the id belongs to another tenant
            // and the query filter hid it. Either way the work is already accepted;
            // accepting it twice would run the same request twice.
            _context.ChangeTracker.Clear();

            _logger.LogInformation(
                "Run {RunId} was accepted concurrently; treating this as a duplicate.", runId);

            return new EnqueueResult(runId, RunStatus.Queued, AlreadyQueued: true);
        }

        return new EnqueueResult(runId, RunStatus.Queued, AlreadyQueued: false);
    }

    public async Task<CancelOutcome> RequestCancellationAsync(
        Guid runId,
        CancellationToken cancellationToken)
    {
        var run = await _context.AgentRuns.FirstOrDefaultAsync(
            candidate => candidate.Id == runId, cancellationToken);

        if (run is null)
        {
            return CancelOutcome.NotFound;
        }

        switch (run.Status)
        {
            case RunStatus.Completed:
            case RunStatus.Failed:
            case RunStatus.Cancelled:
                return CancelOutcome.AlreadyFinished;

            case RunStatus.Pending:
            case RunStatus.Queued:
                // Nothing has started, so it can be settled here and now.
                run.Status = RunStatus.Cancelled;
                run.CancelRequested = true;
                run.CompletedAt = DateTimeOffset.UtcNow;
                run.FailureReason = "Cancelled before execution began.";

                await _context.SaveChangesAsync(cancellationToken);

                return CancelOutcome.CancelledImmediately;

            default:
                // Running or awaiting approval: only the worker holding it can stop it.
                run.CancelRequested = true;

                await _context.SaveChangesAsync(cancellationToken);

                return CancelOutcome.CancellationRequested;
        }
    }

    public Task<bool> IsCancellationRequestedAsync(
        Guid runId,
        CancellationToken cancellationToken) =>
        _context.AgentRuns
            .AsNoTracking()
            .Where(run => run.Id == runId)
            .Select(run => run.CancelRequested)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task SettleAsync(
        Guid runId,
        RunStatus status,
        string failureReason,
        CancellationToken cancellationToken)
    {
        var run = await _context.AgentRuns.FirstOrDefaultAsync(
            candidate => candidate.Id == runId, cancellationToken);

        if (run is null)
        {
            _logger.LogWarning("Cannot settle run {RunId}: it is not in this tenant.", runId);
            return;
        }

        run.Status = status;
        run.FailureReason = failureReason;
        run.ClaimedAt = null;
        run.ClaimedBy = null;
        run.CompletedAt = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

}
