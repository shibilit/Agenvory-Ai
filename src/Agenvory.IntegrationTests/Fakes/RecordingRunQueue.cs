using Agenvory.Application.Interfaces;
using Agenvory.Domain.Enums;

namespace Agenvory.IntegrationTests.Fakes;

/// <summary>
/// An in-memory <see cref="IRunQueue"/> for the API behaviour tests, so they assert
/// what the endpoints accept and report without needing a database or a worker. The
/// real queue — the claim, the lease, the recovery — is covered against PostgreSQL in
/// the persistence tests.
/// </summary>
public sealed class RecordingRunQueue : IRunQueue
{
    private readonly Dictionary<Guid, RunStatus> _runs = [];

    public List<(Guid RunId, string UserInput, Guid? ConversationId, Guid? UserId)> Enqueued
    { get; } = [];

    public List<Guid> CancelRequests { get; } = [];

    /// <summary>Forces the outcome the next cancel request returns.</summary>
    public CancelOutcome? NextCancelOutcome { get; set; }

    /// <summary>Pretends a run exists in this state, without going through enqueue.</summary>
    public void Seed(Guid runId, RunStatus status) => _runs[runId] = status;

    public Task<EnqueueResult> EnqueueAsync(
        Guid runId,
        string userInput,
        Guid? conversationId,
        Guid? userId,
        CancellationToken cancellationToken)
    {
        if (_runs.TryGetValue(runId, out var existing))
        {
            return Task.FromResult(new EnqueueResult(runId, existing, AlreadyQueued: true));
        }

        Enqueued.Add((runId, userInput, conversationId, userId));
        _runs[runId] = RunStatus.Queued;

        return Task.FromResult(new EnqueueResult(runId, RunStatus.Queued, AlreadyQueued: false));
    }

    public Task<CancelOutcome> RequestCancellationAsync(
        Guid runId,
        CancellationToken cancellationToken)
    {
        CancelRequests.Add(runId);

        if (NextCancelOutcome is { } forced)
        {
            return Task.FromResult(forced);
        }

        if (!_runs.TryGetValue(runId, out var status))
        {
            return Task.FromResult(CancelOutcome.NotFound);
        }

        return Task.FromResult(status switch
        {
            RunStatus.Queued or RunStatus.Pending => CancelOutcome.CancelledImmediately,
            RunStatus.Running => CancelOutcome.CancellationRequested,
            _ => CancelOutcome.AlreadyFinished,
        });
    }

    public Task<bool> IsCancellationRequestedAsync(
        Guid runId,
        CancellationToken cancellationToken) =>
        Task.FromResult(CancelRequests.Contains(runId));

    public Task SettleAsync(
        Guid runId,
        RunStatus status,
        string failureReason,
        CancellationToken cancellationToken)
    {
        _runs[runId] = status;
        return Task.CompletedTask;
    }

    public void Reset()
    {
        _runs.Clear();
        Enqueued.Clear();
        CancelRequests.Clear();
        NextCancelOutcome = null;
    }
}
