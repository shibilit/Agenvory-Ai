using System.ComponentModel.DataAnnotations;
using Agenvory.API.Contracts;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Entities;
using Agenvory.Infrastructure.AI.Claude;

namespace Agenvory.API.Extensions;

/// <summary>
/// Multi-agent runs.
/// </summary>
/// <remarks>
/// These endpoints execute synchronously: the request waits for the whole run. That is
/// fine for a run of a few tasks but not for production — Milestone 8 puts runs on a
/// durable queue so this returns a run id immediately and the Worker executes it.
/// The response shape already carries the run id, so that change does not break
/// callers that read it.
/// </remarks>
public static class RunEndpoints
{
    public static IEndpointRouteBuilder MapRunEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/api/v1/runs").WithTags("Runs");

        group.MapPost("/", async (
            StartRunRequest request,
            IAgentOrchestrator orchestrator,
            IRunRepository runs,
            CancellationToken cancellationToken) =>
        {
            if (Validate(request) is { } validationProblem)
            {
                return validationProblem;
            }

            var runId = request.RunId ?? Guid.NewGuid();

            // Created before any agent runs, so the run is visible while it is still
            // going and the usage ledger has a run id to correlate against.
            await runs.StartAsync(
                runId, request.Message, request.ConversationId, request.UserId,
                cancellationToken);

            var result = await orchestrator.RunAsync(request.Message, runId, cancellationToken);
            var cost = EstimateRunCost(result);

            await runs.CompleteAsync(result, cost, cancellationToken);

            return Results.Ok(ToResponse(result));
        })
        .WithName("StartRun")
        .WithSummary("Plans and executes a multi-agent run, then returns the result.");

        group.MapGet("/", async (
            IRunRepository runs,
            CancellationToken cancellationToken,
            int limit = 25) =>
        {
            var history = await runs.ListRecentAsync(limit, cancellationToken);

            return Results.Ok(history.Select(ToSummary).ToList());
        })
        .WithName("ListRuns")
        .WithSummary("Lists this organization's recent runs, newest first.");

        group.MapGet("/{id:guid}", async (
            Guid id,
            IRunRepository runs,
            CancellationToken cancellationToken) =>
        {
            var run = await runs.FindAsync(id, cancellationToken);

            return run is null
                ? Results.Problem(
                    title: "No such run.",
                    detail: $"This organization has no run with id {id}.",
                    statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(ToPersistedResponse(run));
        })
        .WithName("GetRun")
        .WithSummary("Returns a persisted run with its agent executions.");

        group.MapGet("/{id:guid}/executions", async (
            Guid id,
            IRunRepository runs,
            CancellationToken cancellationToken) =>
        {
            var run = await runs.FindAsync(id, cancellationToken);

            if (run is null)
            {
                return Results.Problem(
                    title: "No such run.",
                    detail: $"This organization has no run with id {id}.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var executions = await runs.ListExecutionsAsync(id, cancellationToken);

            return Results.Ok(executions.Select(ToExecutionResponse).ToList());
        })
        .WithName("GetRunExecutions")
        .WithSummary("Returns what each agent did in a run, in order.");

        group.MapPost("/plan", async (
            StartRunRequest request,
            IAgentOrchestrator orchestrator,
            CancellationToken cancellationToken) =>
        {
            if (Validate(request) is { } validationProblem)
            {
                return validationProblem;
            }

            var plan = await orchestrator.PlanAsync(
                request.Message, request.RunId, cancellationToken);

            var levels = plan.Plan is null
                ? []
                : TaskPlanScheduler.BuildLevels(plan.Plan)
                    .Select(level => (IReadOnlyList<string>)level.Select(t => t.Id).ToList())
                    .ToList();

            var response = new PlanResponse(
                RunId: plan.RunId,
                Valid: plan.Success,
                Goal: plan.Plan?.Goal,
                Tasks: plan.Plan?.Tasks
                    .Select(t => new PlanTaskResponse(t.Id, t.Agent, t.Description, t.DependsOn))
                    .ToList() ?? [],
                ExecutionLevels: levels,
                Errors: plan.Errors,
                InputTokens: plan.InputTokens,
                OutputTokens: plan.OutputTokens,
                EstimatedCostUsd: null,
                DurationMs: plan.DurationMs);

            // An unusable plan is the planner's output failing its contract, not a
            // malformed client request — hence 422 rather than 400.
            return plan.Success
                ? Results.Ok(response)
                : Results.Json(response, statusCode: StatusCodes.Status422UnprocessableEntity);
        })
        .WithName("PlanRun")
        .WithSummary("Produces and validates a task plan without executing it.");

        return routes;
    }

    private static IResult? Validate(StartRunRequest request)
    {
        var results = new List<ValidationResult>();

        if (Validator.TryValidateObject(request, new ValidationContext(request), results, true))
        {
            return null;
        }

        return Results.ValidationProblem(results
            .GroupBy(r => r.MemberNames.FirstOrDefault() ?? "request")
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => r.ErrorMessage ?? "Invalid value.").ToArray()));
    }

    private static RunResponse ToResponse(RunResult result) => new(
        RunId: result.RunId,
        Status: result.Status.ToString(),
        Goal: result.Goal,
        FinalOutput: result.FinalOutput,
        ReviewApproved: result.ReviewApproved,
        ReviewIterations: result.ReviewIterations,
        FailureReason: result.FailureReason,
        InputTokens: result.InputTokens,
        OutputTokens: result.OutputTokens,
        EstimatedCostUsd: EstimateRunCost(result),
        DurationMs: result.DurationMs,
        Executions: result.Executions
            .Select(e => new ExecutionResponse(
                Order: e.Order,
                TaskId: e.TaskId,
                Agent: e.Agent,
                Description: e.Description,
                Status: e.Status.ToString(),
                Output: e.Output,
                FailureReason: e.FailureReason,
                InputTokens: e.InputTokens,
                OutputTokens: e.OutputTokens,
                Model: e.Model,
                DurationMs: e.DurationMs,
                Attempts: e.Attempts))
            .ToList());

    private static RunSummaryResponse ToSummary(AgentRun run) => new(
        RunId: run.Id,
        Status: run.Status.ToString(),
        Goal: run.Goal,
        UserInput: run.UserInput,
        ReviewApproved: run.ReviewApproved,
        InputTokens: run.InputTokens,
        OutputTokens: run.OutputTokens,
        EstimatedCostUsd: run.EstimatedCostUsd,
        DurationMs: run.DurationMs,
        CreatedAt: run.CreatedAt,
        CompletedAt: run.CompletedAt);

    private static RunResponse ToPersistedResponse(AgentRun run) => new(
        RunId: run.Id,
        Status: run.Status.ToString(),
        Goal: run.Goal ?? run.UserInput,
        FinalOutput: run.FinalOutput ?? string.Empty,
        ReviewApproved: run.ReviewApproved,
        ReviewIterations: run.ReviewIterations,
        FailureReason: run.FailureReason,
        InputTokens: run.InputTokens,
        OutputTokens: run.OutputTokens,
        EstimatedCostUsd: run.EstimatedCostUsd,
        DurationMs: run.DurationMs,
        Executions: run.Executions
            .OrderBy(e => e.ExecutionOrder)
            .Select(ToExecutionResponse)
            .ToList());

    private static ExecutionResponse ToExecutionResponse(AgentExecution execution) => new(
        Order: execution.ExecutionOrder,
        TaskId: execution.TaskId,
        Agent: execution.AgentName,
        Description: execution.Description ?? string.Empty,
        Status: execution.Status.ToString(),
        Output: execution.Output ?? string.Empty,
        FailureReason: execution.FailureReason,
        InputTokens: execution.InputTokens,
        OutputTokens: execution.OutputTokens,
        Model: execution.Model,
        DurationMs: execution.DurationMs,
        Attempts: execution.Attempts);

    /// <summary>
    /// Sums per-execution cost. A run can span models, so it is priced execution by
    /// execution; the total is null if any priced-model lookup fails, because a partial
    /// sum presented as the run's cost would understate the bill.
    /// </summary>
    private static decimal? EstimateRunCost(RunResult result)
    {
        var total = 0m;

        foreach (var execution in result.Executions)
        {
            if (execution.InputTokens == 0 && execution.OutputTokens == 0)
            {
                continue;
            }

            if (execution.Model is null)
            {
                return null;
            }

            var cost = ModelPricing.EstimateCostUsd(
                execution.Model, execution.InputTokens, execution.OutputTokens);

            if (cost is null)
            {
                return null;
            }

            total += cost.Value;
        }

        return total;
    }
}
