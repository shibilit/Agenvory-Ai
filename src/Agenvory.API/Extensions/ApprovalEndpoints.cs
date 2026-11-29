using System.ComponentModel.DataAnnotations;
using Agenvory.API.Auth;
using Agenvory.Application.Interfaces;
using Agenvory.Domain.Enums;

namespace Agenvory.API.Extensions;

/// <summary>
/// The queue of actions a human was asked about.
/// </summary>
/// <remarks>
/// <b>Answering here records a decision; it does not run anything.</b> A tool needing
/// approval is refused at the moment it is called, and an approval granted afterwards
/// does not go back and execute it. Acting on a decision needs a run that can pause at
/// the call and resume after the answer, which means persisting the orchestrator's
/// state — architecture rather than a missing endpoint. Every response here says so in
/// <c>note</c>, because a queue that looks like it authorizes something and does not is
/// worse than no queue at all.
/// </remarks>
public static class ApprovalEndpoints
{
    private const string Caveat =
        "Recorded. This does not execute the action: approving is a decision written " +
        "down, not a thing that happens. Re-running the request is what acts on it.";

    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/api/v1/approvals").WithTags("Approvals");

        group.MapGet("/", async (
            IApprovalService approvals,
            CancellationToken cancellationToken,
            string? status = null,
            int limit = 50) =>
        {
            ApprovalStatus? parsed = null;

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<ApprovalStatus>(status, ignoreCase: true, out var value))
                {
                    // Naming the valid values rather than just refusing: the caller is
                    // filtering a queue and a list of options is the useful answer.
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["status"] =
                        [
                            "Must be one of: " +
                            string.Join(", ", Enum.GetNames<ApprovalStatus>()) + ".",
                        ],
                    });
                }

                parsed = value;
            }

            var queue = await approvals.ListAsync(parsed, limit, cancellationToken);

            return Results.Ok(queue.Select(ToResponse).ToList());
        })
        .WithName("ListApprovals")
        .WithSummary("Actions that were refused pending a human decision, newest first.");

        group.MapGet("/{id:guid}", async (
            Guid id,
            IApprovalService approvals,
            CancellationToken cancellationToken) =>
        {
            var approval = await approvals.FindAsync(id, cancellationToken);

            return approval is null ? NotFound(id) : Results.Ok(ToResponse(approval));
        })
        .WithName("GetApproval")
        .WithSummary("One request, with the input that was asked for.");

        group.MapPost("/{id:guid}/approve", async (
            Guid id,
            DecisionRequest? request,
            HttpContext http,
            IApprovalService approvals,
            CancellationToken cancellationToken) =>
            await DecideAsync(id, true, request, http, approvals, cancellationToken))
        .WithName("ApproveRequest")
        .WithSummary("Records approval. Does not execute the action.");

        group.MapPost("/{id:guid}/reject", async (
            Guid id,
            DecisionRequest? request,
            HttpContext http,
            IApprovalService approvals,
            CancellationToken cancellationToken) =>
            await DecideAsync(id, false, request, http, approvals, cancellationToken))
        .WithName("RejectRequest")
        .WithSummary("Records rejection, with a reason.");

        return routes;
    }

    private static async Task<IResult> DecideAsync(
        Guid id,
        bool approved,
        DecisionRequest? request,
        HttpContext http,
        IApprovalService approvals,
        CancellationToken cancellationToken)
    {
        if (request?.Note is { Length: > 1000 })
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["note"] = ["A note may be at most 1000 characters."],
            });
        }

        var decided = await approvals.DecideAsync(
            id,
            approved,
            // From the token, never the body. Who decided is the whole value of the
            // record, and a caller that could name someone else could forge it.
            http.User.UserId(),
            request?.Note,
            cancellationToken);

        // Null covers "no such id" and "somebody already answered it" alike. Both mean
        // there is no pending request with that id, which is what 404 says.
        return decided is null
            ? NotFound(id)
            : Results.Ok(ToResponse(decided) with { Note = Caveat });
    }

    private static IResult NotFound(Guid id) =>
        Results.Problem(
            title: "No pending approval with that id.",
            detail:
                $"There is no pending approval {id} in this organization. It may never " +
                "have existed, or somebody may have answered it already.",
            statusCode: StatusCodes.Status404NotFound);

    private static ApprovalResponse ToResponse(ApprovalRequest approval) => new(
        approval.Id,
        approval.RunId,
        approval.ActionDescription,
        approval.ActionPayload,
        approval.Status.ToString(),
        approval.DecidedBy,
        approval.DecidedAt,
        approval.DecisionNote,
        approval.CreatedAt,
        Note: null);
}

public sealed class DecisionRequest
{
    /// <summary>Why. Worth writing for a rejection; the record is the point.</summary>
    [StringLength(1000)]
    public string? Note { get; set; }
}

/// <param name="Note">
/// Set on a decision response to say plainly that nothing was executed. Null when
/// listing, where there is no decision to qualify.
/// </param>
public sealed record ApprovalResponse(
    Guid Id,
    Guid RunId,
    string ActionDescription,
    string? ActionPayload,
    string Status,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionNote,
    DateTimeOffset CreatedAt,
    string? Note
);
