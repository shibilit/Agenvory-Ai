using System.ComponentModel.DataAnnotations;
using Agenvory.API.Contracts;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Domain.Enums;

namespace Agenvory.API.Extensions;

/// <summary>
/// Reading, recording and deleting this organization's long-term memory.
/// </summary>
/// <remarks>
/// This is the operator's view of what agents will be told in future runs, which is why
/// it shows expired memories and the provenance of every row. Curating memory here is the
/// supported way to put facts in front of agents; an agent writing its own is off by
/// default.
/// </remarks>
public static class MemoryEndpoints
{
    public static IEndpointRouteBuilder MapMemoryEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/api/v1/memories").WithTags("Memory");

        group.MapGet("/", async (
            IMemoryService memory,
            CancellationToken cancellationToken,
            string? category = null,
            int limit = 50,
            bool includeExpired = false) =>
        {
            var stored = await memory.ListAsync(
                category, limit, includeExpired, cancellationToken);

            return Results.Ok(stored.Select(ToResponse).ToList());
        })
        .WithName("ListMemories")
        .WithSummary("Lists stored memories, newest first.");

        // A GET rather than a POST: it reads, it is safe to retry, and a search an
        // operator can paste into a browser is the quickest way to see what an agent
        // would have been given for a request.
        group.MapGet("/search", async (
            IMemoryService memory,
            CancellationToken cancellationToken,
            string? q = null,
            string? category = null,
            int? limit = null) =>
        {
            var matches = await memory.RecallAsync(
                new MemoryQuery(q ?? string.Empty, category, limit), cancellationToken);

            return Results.Ok(new MemorySearchResponse(
                Query: q ?? string.Empty,
                Count: matches.Count,
                Matches: matches
                    .Select(m => new MemoryMatchResponse(ToResponse(m.Memory), m.Rank))
                    .ToList()));
        })
        .WithName("SearchMemories")
        .WithSummary("Ranked search over memory, exactly as a run's recall sees it.");

        group.MapGet("/{id:guid}", async (
            Guid id,
            IMemoryService memory,
            CancellationToken cancellationToken) =>
        {
            var stored = await memory.FindAsync(id, cancellationToken);

            // A memory belonging to another organization is filtered out of the query, so
            // it reaches here as null and is reported as absent. Telling a caller that an
            // id exists but is not theirs would itself leak something.
            return stored is null
                ? Results.Problem(
                    title: "Memory not found.",
                    detail: $"No memory with id {id} in this organization.",
                    statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(ToResponse(stored));
        })
        .WithName("GetMemory")
        .WithSummary("One memory, including an expired one.");

        group.MapPost("/", async (
            CreateMemoryRequest request,
            IMemoryService memory,
            CancellationToken cancellationToken) =>
        {
            var validationResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(
                    request, new ValidationContext(request), validationResults, true))
            {
                return Results.ValidationProblem(validationResults
                    .GroupBy(r => r.MemberNames.FirstOrDefault() ?? "request")
                    .ToDictionary(
                        g => g.Key,
                        g => g.Select(r => r.ErrorMessage ?? "Invalid value.").ToArray()));
            }

            try
            {
                var stored = await memory.RememberAsync(
                    new NewMemory(
                        Content: request.Content,
                        Category: request.Category,
                        Metadata: request.Metadata,
                        // Fixed, not taken from the request. See CreateMemoryRequest.
                        Source: MemorySource.Operator,
                        ExpiresAt: request.ExpiresAt),
                    cancellationToken);

                return Results.Created(
                    $"/api/v1/memories/{stored.Id}", ToResponse(stored));
            }
            catch (ArgumentException ex)
            {
                // Length and JSON validity are the service's to decide, so that the API
                // and the agent tool cannot disagree about what is storable.
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["content"] = [ex.Message],
                });
            }
        })
        .WithName("CreateMemory")
        .WithSummary("Records a memory, attributed to the operator.");

        group.MapDelete("/{id:guid}", async (
            Guid id,
            IMemoryService memory,
            CancellationToken cancellationToken) =>
        {
            var deleted = await memory.ForgetAsync(id, cancellationToken);

            return deleted
                ? Results.NoContent()
                : Results.Problem(
                    title: "Memory not found.",
                    detail: $"No memory with id {id} in this organization.",
                    statusCode: StatusCodes.Status404NotFound);
        })
        .WithName("DeleteMemory")
        .WithSummary("Deletes a memory outright. Use an expiry for a fact that merely aged.");

        return routes;
    }

    private static MemoryResponse ToResponse(StoredMemory memory) => new(
        Id: memory.Id,
        Content: memory.Content,
        Category: memory.Category,
        Metadata: memory.Metadata,
        Source: memory.Source.ToString(),
        CreatedByRunId: memory.CreatedByRunId,
        ExpiresAt: memory.ExpiresAt,
        Expired: memory.IsExpired(DateTimeOffset.UtcNow),
        CreatedAt: memory.CreatedAt);
}
