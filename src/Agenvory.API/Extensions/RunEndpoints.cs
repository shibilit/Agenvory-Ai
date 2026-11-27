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
            IRunQueue queue,
            CancellationToken cancellationToken) =>
        {
            if (Validate(request) is { } validationProblem)
            {
                return validationProblem;
            }

            var runId = request.RunId ?? Guid.NewGuid();

            var accepted = await queue.EnqueueAsync(
                runId, request.Message, request.ConversationId, request.UserId,
                cancellationToken);

            var response = new RunAcceptedResponse(
                RunId: accepted.RunId,
                Status: accepted.Status.ToString(),
                AlreadyQueued: accepted.AlreadyQueued,
                Message: accepted.AlreadyQueued
                    ? "This run was already accepted; nothing new was queued."
                    : "Run accepted. Poll the run to follow its progress.");

            // 202, not 200: the work has been accepted, not done. The Location header
            // points at where the result will appear.
            return Results.Accepted($"/api/v1/runs/{accepted.RunId}", response);
        })
        .WithName("StartRun")
        .WithSummary("Accepts a multi-agent run for background execution and returns its id.");

        group.MapPost("/{id:guid}/cancel", async (
            Guid id,
            IRunQueue queue,
            CancellationToken cancellationToken) =>
        {
            var outcome = await queue.RequestCancellationAsync(id, cancellationToken);

            if (outcome == CancelOutcome.NotFound)
            {
                return Results.Problem(
                    title: "No such run.",
                    detail: $"This organization has no run with id {id}.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var response = new CancelRunResponse(
                RunId: id,
                Outcome: outcome.ToString(),
                Message: outcome switch
                {
                    CancelOutcome.CancelledImmediately =>
                        "The run had not started and is now cancelled.",

                    // Cooperative: nothing here can reach into the worker and halt it.
                    CancelOutcome.CancellationRequested =>
                        "The run is executing. The worker has been asked to stop and " +
                        "will settle the run shortly.",

                    _ => "The run had already finished, so there was nothing to cancel.",
                });

            // 409 for a finished run: the request was understood but conflicts with the
            // run's state, and a 200 would imply something was cancelled.
            return outcome == CancelOutcome.AlreadyFinished
                ? Results.Json(response, statusCode: StatusCodes.Status409Conflict)
                : Results.Accepted($"/api/v1/runs/{id}", response);
        })
        .WithName("CancelRun")
        .WithSummary("Asks for a run to stop, cancelling it outright if it has not started.");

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

}
