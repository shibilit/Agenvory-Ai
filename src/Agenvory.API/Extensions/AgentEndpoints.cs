using System.ComponentModel.DataAnnotations;
using Agenvory.API.Contracts;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Agenvory.Infrastructure.AI.Claude;
using Microsoft.Extensions.Options;

namespace Agenvory.API.Extensions;

/// <summary>
/// The Agent Playground: list the built-in agents and run one on its own. Multi-agent
/// runs go through the orchestrator and are accepted asynchronously instead.
/// </summary>
public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/api/v1/agents").WithTags("Agents");

        group.MapGet("/", (
            IAgentRegistry registry,
            IAgentToolPolicy toolPolicy,
            IOptions<ClaudeOptions> claudeOptions) =>
            Results.Ok(registry.Definitions
                .Select(definition => ToSummary(definition, toolPolicy, claudeOptions.Value))
                .ToList()))
        .WithName("ListAgents")
        .WithSummary("Lists the built-in agents with their tool permissions and limits.");

        group.MapGet("/{name}", (
            string name,
            IAgentRegistry registry,
            IAgentToolPolicy toolPolicy,
            IOptions<ClaudeOptions> claudeOptions) =>
        {
            if (!registry.TryGet(name, out var agent) || agent is null)
            {
                return UnknownAgent(name, registry);
            }

            return Results.Ok(ToSummary(agent.Definition, toolPolicy, claudeOptions.Value));
        })
        .WithName("GetAgent")
        .WithSummary("Describes one agent.");

        group.MapPost("/{name}/run", async (
            string name,
            RunAgentRequest request,
            IAgentRegistry registry,
            CancellationToken cancellationToken) =>
        {
            if (!registry.TryGet(name, out var agent) || agent is null)
            {
                return UnknownAgent(name, registry);
            }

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

            var runId = request.RunId ?? Guid.NewGuid();

            var result = await agent.ExecuteAsync(
                new AgentContext(
                    RunId: runId,
                    UserRequest: request.Request,
                    PreviousResults: request.PreviousResults ?? string.Empty),
                cancellationToken);

            var response = new RunAgentResponse(
                Agent: result.AgentName,
                Role: agent.Role,
                RunId: runId,
                Output: result.Output,
                Success: result.Success,
                FailureReason: result.FailureReason,
                Model: result.Model,
                InputTokens: result.InputTokens,
                OutputTokens: result.OutputTokens,
                EstimatedCostUsd: result.Model is null
                    ? null
                    : ModelPricing.EstimateCostUsd(
                        result.Model, result.InputTokens, result.OutputTokens),
                DurationMs: result.DurationMs,
                StopReason: result.StopReason);

            // A refusal, a truncation or an empty reply means the model answered and the
            // answer is unusable — that is a 200 carrying success: false. A timeout or an
            // unreachable provider is an upstream fault, which is a 502.
            return result.Failure switch
            {
                AgentFailure.TimedOut or AgentFailure.ProviderError => Results.Problem(
                    title: $"The {result.AgentName} agent could not complete its turn.",
                    detail: result.FailureReason,
                    statusCode: StatusCodes.Status502BadGateway,
                    extensions: new Dictionary<string, object?>
                    {
                        ["agent"] = result.AgentName,
                        ["runId"] = runId,
                        ["failure"] = result.Failure.ToString(),
                        ["retryable"] = result.Retryable,
                        ["durationMs"] = result.DurationMs,
                    }),
                _ => Results.Ok(response),
            };
        })
        .WithName("RunAgent")
        .WithSummary("Runs one agent on a request and returns its output with token usage.");

        return routes;
    }

    /// <summary>
    /// Describes an agent as it actually is at run time.
    /// </summary>
    /// <remarks>
    /// AllowedTools reports the EFFECTIVE permission set — what the agent declares plus
    /// anything configuration grants it — resolved through the same policy the agent
    /// itself uses. Reporting only the declared list would make this endpoint lie: an
    /// agent granted a dozen MCP tools would appear to have two, and this is the
    /// endpoint someone would audit permissions with.
    /// </remarks>
    private static AgentSummary ToSummary(
        AgentDefinition definition,
        IAgentToolPolicy toolPolicy,
        ClaudeOptions options) =>
        new(
            Name: definition.Name,
            Role: definition.Role,
            Description: definition.Description,
            AllowedTools: toolPolicy.Resolve(definition.Name, definition.AllowedTools),
            // Null on the definition means "use the configured default", so the listing
            // shows what would actually be sent rather than a blank.
            Model: definition.Model ?? options.Model,
            MaxTokens: definition.MaxTokens ?? options.MaxTokens,
            TimeoutSeconds: definition.TimeoutSeconds,
            RequiresApproval: definition.RequiresApproval);

    private static IResult UnknownAgent(string name, IAgentRegistry registry) =>
        Results.Problem(
            title: "No such agent.",
            detail: $"'{name}' is not a registered agent.",
            statusCode: StatusCodes.Status404NotFound,
            extensions: new Dictionary<string, object?>
            {
                ["knownAgents"] = registry.Definitions.Select(d => d.Name).ToArray(),
            });
}
