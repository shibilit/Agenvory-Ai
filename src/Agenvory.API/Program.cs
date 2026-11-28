using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Agenvory.API.Contracts;
using Agenvory.API.Extensions;
using Agenvory.Application;
using Agenvory.Application.Exceptions;
using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure;
using Agenvory.Infrastructure.AI.Claude;
using Agenvory.Infrastructure.Configuration;
using Agenvory.Infrastructure.Tools;

var builder = WebApplication.CreateBuilder(args);

// Local development convenience: pick up the git-ignored .env. Real environment
// variables and secret managers take precedence.
builder.Configuration.AddDotEnvFile(builder.Configuration);

// OpenAPI document for /openapi/v1.json (see https://aka.ms/aspnet/openapi).
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();

builder.Services.AddAgenvoryApplication(builder.Configuration);
builder.Services.AddAgenvoryInfrastructure(builder.Configuration);

var app = builder.Build();

// Create the file tools' sandbox up front, so the directory the agents are confined to
// exists and is visible to whoever is running this.
app.Services.GetRequiredService<WorkspaceSandbox>().EnsureRootExists();

// Connect the configured MCP servers before serving requests, so the tool catalogue is
// complete when the first agent runs. A server that will not start is logged and
// skipped; GET /api/v1/mcp reports what happened.
await app.Services.InitializeAgenvoryMcpAsync();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Liveness probe. Dependency checks (PostgreSQL, Claude API) are added with the
// milestones that introduce those dependencies.
app.MapHealthChecks("/health");

app.MapGet("/api/v1/ping", () => Results.Ok(new
{
    service = "Agenvory.API",
    status = "ok",
    utc = DateTimeOffset.UtcNow
}))
.WithName("Ping")
.WithSummary("Foundation smoke-test endpoint.");

// Milestone 3: list the built-in agents and run one on its own.
app.MapAgentEndpoints();

// Milestone 4: plan and execute a multi-agent run.
app.MapRunEndpoints();

// Milestone 5: token and cost reporting from the usage ledger.
app.MapUsageEndpoints();

// Milestone 6: the tool catalogue.
app.MapToolEndpoints();

// Milestone 7: which MCP servers are connected and who may use their tools.
app.MapMcpEndpoints();

// Milestone 9: what agents will be told in future runs.
app.MapMemoryEndpoints();

// Milestone 2: proves the Claude provider end to end. Agent and run endpoints, which
// are asynchronous and return a run id, arrive with the orchestrator.
app.MapPost("/api/v1/ai/complete", async (
    CompletionRequest request,
    IAIProvider provider,
    CancellationToken cancellationToken) =>
{
    var validationResults = new List<ValidationResult>();
    if (!Validator.TryValidateObject(request, new ValidationContext(request), validationResults, true))
    {
        return Results.ValidationProblem(validationResults
            .GroupBy(r => r.MemberNames.FirstOrDefault() ?? "request")
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => r.ErrorMessage ?? "Invalid value.").ToArray()));
    }

    var stopwatch = Stopwatch.StartNew();

    try
    {
        var response = await provider.GenerateAsync(
            new AIRequest(
                SystemPrompt: request.SystemPrompt ?? "You are a helpful assistant.",
                UserMessage: request.Message,
                Model: request.Model,
                MaxTokens: request.MaxTokens,
                AgentName: "ai-complete-endpoint"),
            cancellationToken);

        stopwatch.Stop();

        return Results.Ok(new CompletionResponse(
            Content: response.Content,
            Model: response.Model,
            InputTokens: response.InputTokens,
            OutputTokens: response.OutputTokens,
            EstimatedCostUsd: ModelPricing.EstimateCostUsd(
                response.Model, response.InputTokens, response.OutputTokens),
            DurationMs: stopwatch.ElapsedMilliseconds,
            StopReason: response.StopReason,
            Refused: response.IsRefusal,
            Truncated: string.Equals(
                response.StopReason, "max_tokens", StringComparison.OrdinalIgnoreCase)));
    }
    catch (AIProviderException ex)
    {
        // The upstream model call failed. 502 says the fault is not the caller's; the
        // retryable flag tells a client whether repeating the request can help.
        return Results.Problem(
            title: "The AI provider call failed.",
            detail: ex.Message,
            statusCode: StatusCodes.Status502BadGateway,
            extensions: new Dictionary<string, object?>
            {
                ["retryable"] = ex.IsRetryable,
                ["providerStatusCode"] = ex.StatusCode,
                ["errorType"] = ex.ErrorType,
            });
    }
})
.WithName("CreateCompletion")
.WithSummary("Sends one prompt to Claude and returns the reply with its token usage.");

app.Run();

// Exposes the implicitly generated Program type to the integration test host.
public partial class Program;
