using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Agenvory.Infrastructure.Repositories;

/// <inheritdoc cref="IRunRepository"/>
public sealed class RunRepository : IRunRepository
{
    private static readonly JsonSerializerOptions PlanJsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;
    private readonly ILogger<RunRepository> _logger;

    public RunRepository(
        AppDbContext context,
        ITenantContext tenant,
        ILogger<RunRepository> logger)
    {
        _context = context;
        _tenant = tenant;
        _logger = logger;
    }

    public async Task StartAsync(
        Guid runId,
        string userInput,
        Guid? conversationId,
        Guid? userId,
        CancellationToken cancellationToken)
    {
        // A caller may supply a run id that already exists; re-running it would violate
        // the primary key, so treat an existing row as already started.
        var exists = await _context.AgentRuns
            .AnyAsync(r => r.Id == runId, cancellationToken);

        if (exists)
        {
            _logger.LogWarning("Run {RunId} already exists; not creating it again.", runId);
            return;
        }

        _context.AgentRuns.Add(new AgentRun
        {
            Id = runId,
            OrganizationId = _tenant.OrganizationId,
            ConversationId = conversationId,
            UserId = userId,
            UserInput = userInput,
            Status = RunStatus.Running,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task CompleteAsync(
        RunResult result,
        decimal? estimatedCostUsd,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        var run = await _context.AgentRuns
            .Include(r => r.Executions)
            .FirstOrDefaultAsync(r => r.Id == result.RunId, cancellationToken);

        if (run is null)
        {
            // StartAsync should have created it. Recover rather than lose the record of
            // a run that actually happened.
            _logger.LogWarning(
                "Run {RunId} was not started before completing; inserting it now.", result.RunId);

            run = new AgentRun
            {
                Id = result.RunId,
                OrganizationId = _tenant.OrganizationId,
                UserInput = result.Goal,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            _context.AgentRuns.Add(run);
        }

        run.Status = result.Status;
        run.Goal = result.Goal;
        run.FinalOutput = result.FinalOutput;
        run.PlanJson = result.Plan is null
            ? null
            : JsonSerializer.Serialize(result.Plan, PlanJsonOptions);
        run.ReviewApproved = result.ReviewApproved;
        run.ReviewIterations = result.ReviewIterations;
        run.InputTokens = result.InputTokens;
        run.OutputTokens = result.OutputTokens;
        run.EstimatedCostUsd = estimatedCostUsd;
        run.DurationMs = result.DurationMs;
        run.FailureReason = result.FailureReason;
        run.CompletedAt = DateTimeOffset.UtcNow;

        var existingByTaskId = run.Executions.ToDictionary(e => e.TaskId, StringComparer.Ordinal);

        foreach (var execution in result.Executions)
        {
            if (existingByTaskId.TryGetValue(execution.TaskId, out var row))
            {
                // One row per task: a retry or a revision updates it rather than adding
                // another, so the history shows where each task ended up.
                Apply(row, execution);
                continue;
            }

            var created = new AgentExecution
            {
                OrganizationId = _tenant.OrganizationId,
                AgentRunId = run.Id,
                TaskId = execution.TaskId,
            };

            Apply(created, execution);

            // Added explicitly rather than through run.Executions, so the state is
            // unambiguous: Add always means insert.
            _context.AgentExecutions.Add(created);
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<AgentRun?> FindAsync(Guid runId, CancellationToken cancellationToken) =>
        _context.AgentRuns
            .Include(r => r.Executions.OrderBy(e => e.ExecutionOrder))
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);

    public async Task<IReadOnlyList<AgentRun>> ListRecentAsync(
        int limit,
        CancellationToken cancellationToken) =>
        await _context.AgentRuns
            .AsNoTracking()
            .OrderByDescending(r => r.CreatedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentExecution>> ListExecutionsAsync(
        Guid runId,
        CancellationToken cancellationToken) =>
        await _context.AgentExecutions
            .AsNoTracking()
            .Where(e => e.AgentRunId == runId)
            .OrderBy(e => e.ExecutionOrder)
            .ToListAsync(cancellationToken);

    private static void Apply(AgentExecution row, TaskExecution execution)
    {
        row.AgentName = execution.Agent;
        row.Description = execution.Description;
        row.Status = execution.Status;
        row.ExecutionOrder = execution.Order;
        row.Output = execution.Output;
        row.FailureReason = execution.FailureReason;
        row.InputTokens = execution.InputTokens;
        row.OutputTokens = execution.OutputTokens;
        row.Model = execution.Model;
        row.DurationMs = execution.DurationMs;
        row.Attempts = execution.Attempts;
        row.CompletedAt = DateTimeOffset.UtcNow;
    }
}
