using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Entities;

namespace Agenvory.IntegrationTests.Fakes;

/// <summary>
/// An in-memory <see cref="IRunRepository"/> for the API behaviour tests, so they
/// assert what the endpoints do without needing a database. The real repository is
/// covered against PostgreSQL in the persistence tests.
/// </summary>
public sealed class RecordingRunRepository : IRunRepository
{
    private readonly Dictionary<Guid, AgentRun> _runs = [];

    public List<Guid> Started { get; } = [];

    public List<RunResult> Completed { get; } = [];

    public List<decimal?> CompletedCosts { get; } = [];

    public Task StartAsync(
        Guid runId,
        string userInput,
        Guid? conversationId,
        Guid? userId,
        CancellationToken cancellationToken)
    {
        Started.Add(runId);

        _runs[runId] = new AgentRun
        {
            Id = runId,
            UserInput = userInput,
            ConversationId = conversationId,
            UserId = userId,
            Status = Domain.Enums.RunStatus.Running,
        };

        return Task.CompletedTask;
    }

    public Task CompleteAsync(
        RunResult result,
        decimal? estimatedCostUsd,
        CancellationToken cancellationToken)
    {
        Completed.Add(result);
        CompletedCosts.Add(estimatedCostUsd);

        if (!_runs.TryGetValue(result.RunId, out var run))
        {
            run = new AgentRun { Id = result.RunId, UserInput = result.Goal };
            _runs[result.RunId] = run;
        }

        run.Status = result.Status;
        run.Goal = result.Goal;
        run.FinalOutput = result.FinalOutput;
        run.ReviewApproved = result.ReviewApproved;
        run.ReviewIterations = result.ReviewIterations;
        run.InputTokens = result.InputTokens;
        run.OutputTokens = result.OutputTokens;
        run.EstimatedCostUsd = estimatedCostUsd;
        run.DurationMs = result.DurationMs;
        run.FailureReason = result.FailureReason;
        run.CompletedAt = DateTimeOffset.UtcNow;
        run.Executions = result.Executions
            .Select(e => new AgentExecution
            {
                AgentRunId = result.RunId,
                TaskId = e.TaskId,
                AgentName = e.Agent,
                Description = e.Description,
                Status = e.Status,
                ExecutionOrder = e.Order,
                Output = e.Output,
                FailureReason = e.FailureReason,
                InputTokens = e.InputTokens,
                OutputTokens = e.OutputTokens,
                Model = e.Model,
                DurationMs = e.DurationMs,
                Attempts = e.Attempts,
            })
            .ToList();

        return Task.CompletedTask;
    }

    public Task<AgentRun?> FindAsync(Guid runId, CancellationToken cancellationToken) =>
        Task.FromResult(_runs.GetValueOrDefault(runId));

    public Task<IReadOnlyList<AgentRun>> ListRecentAsync(
        int limit,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgentRun>>(_runs.Values
            .OrderByDescending(r => r.CreatedAt)
            .Take(limit)
            .ToList());

    public Task<IReadOnlyList<AgentExecution>> ListExecutionsAsync(
        Guid runId,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgentExecution>>(
            _runs.TryGetValue(runId, out var run)
                ? run.Executions.OrderBy(e => e.ExecutionOrder).ToList()
                : []);

    public void Reset()
    {
        _runs.Clear();
        Started.Clear();
        Completed.Clear();
        CompletedCosts.Clear();
    }
}

/// <summary>Collects usage entries instead of writing them to a database.</summary>
public sealed class RecordingUsageTracker : IUsageTracker
{
    public List<UsageEntry> Entries { get; } = [];

    public Task RecordAsync(UsageEntry entry, CancellationToken cancellationToken)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public void Reset() => Entries.Clear();
}
