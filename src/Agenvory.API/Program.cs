using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Agenvory.Application.Auth;
using Agenvory.API.Auth;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Agenvory.API.Deployment;
using System.Text;
using System.Text.Json.Serialization;
using Agenvory.API.Contracts;
using Agenvory.API.Extensions;
using Agenvory.API.Realtime;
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

builder.Services.AddAgenvoryHealthChecks();
builder.Services.AddProblemDetails();

builder.Services.AddAgenvoryApplication(builder.Configuration);
builder.Services.AddAgenvoryInfrastructure(builder.Configuration);

// Milestone 10: the dashboard is a separate origin, so it needs CORS, and live run
// progress needs a hub plus the service that feeds it.
builder.Services.AddOptions<DashboardOptions>()
    .Bind(builder.Configuration.GetSection(DashboardOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

var dashboardOrigins = builder.Configuration
    .GetSection(DashboardOptions.SectionName)
    .Get<DashboardOptions>()?.AllowedOrigins ?? new DashboardOptions().AllowedOrigins;

builder.Services.AddCors(options => options.AddPolicy(
    DashboardOptions.CorsPolicyName,
    policy => policy
        .WithOrigins(dashboardOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        // Needed by the SignalR WebSocket handshake, and by whatever Milestone 11
        // chooses for auth. Possible only because the origins above are a real list.
        .AllowCredentials()));

// Milestone 11: every endpoint below requires a validated access token.
var authOptions = builder.Configuration
    .GetSection(AuthOptions.SectionName).Get<AuthOptions>()
    ?? throw new InvalidOperationException(
        $"The '{AuthOptions.SectionName}' configuration section is missing.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = authOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = authOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(authOptions.SigningKey)),
            ValidateLifetime = true,
            // No clock skew. The default five minutes would keep a 15-minute token
            // working for twenty, and this system's clocks are its own.
            ClockSkew = TimeSpan.Zero,
            // Keep `sub` as `sub` rather than having it silently remapped to a WS-Fed
            // claim type, so what the issuer wrote is what the reader finds.
            NameClaimType = JwtRegisteredClaimNames.Sub,
            RoleClaimType = ClaimTypes.Role,
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // A browser WebSocket cannot set an Authorization header, so SignalR
                // passes the token as a query parameter instead. Accepted only for the
                // hub path -- allowing tokens in query strings generally would put them
                // into every access log and referrer header on the way past.
                var token = context.Request.Query["access_token"];

                if (!string.IsNullOrEmpty(token)
                    && context.HttpContext.Request.Path.StartsWithSegments(RunHub.Route))
                {
                    context.Token = token;
                }

                return Task.CompletedTask;
            },
        };
    });

// A fallback policy, not an attribute on each endpoint. This is the difference
// between "every endpoint we remembered is protected" and "every endpoint is
// protected unless it says otherwise": an endpoint added next year inherits this
// without anyone thinking about it, and the three that are genuinely public have to
// say AllowAnonymous out loud. Fail-closed is the only sane default for a
// multi-tenant API.
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build());

// HttpTenantContext resolves the organization from the validated token. Registered here
// rather than in Infrastructure: the composition root decides what a tenant means, and a
// host that forgot would now fail to start rather than serve a default organization.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();

// Enum names, not numbers. The PostgreSQL payload already travels as names, and
// leaving the hub on the default options silently sent the browser `4` where the
// dashboard's contract says "TaskFinished" -- a Live feed of bare digits. Keeping one
// representation across both hops also means reordering RunStage cannot quietly
// reinterpret an event in transit.
builder.Services
    .AddSignalR()
    .AddJsonProtocol(options =>
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddHostedService<RunProgressBroadcaster>();

var app = builder.Build();

// `--migrate` applies pending migrations and exits, so a deployment can make the schema
// current as its own step before any application process starts. See DatabaseMigrator
// for why this is not done on the way up.
if (DatabaseMigrator.Requested(args))
{
    return await DatabaseMigrator.RunAsync(
        app.Services, app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger(nameof(DatabaseMigrator)));
}

// A deployment with no Anthropic key still serves everything except the model calls.
// Said once, at warning, because the alternative to a boot failure must not be silence
// — somebody has to be able to tell why their runs fail from the log alone.
var claudeOptions = app.Services.GetRequiredService<IOptions<ClaudeOptions>>().Value;

if (!claudeOptions.IsConfigured)
{
    app.Logger.LogWarning(
        "No Claude__ApiKey is configured. Signing in, the dashboard, memory and run " +
        "history all work; anything that calls the model will fail until a key is set.");
}

// Create the file tools' sandbox up front, so the directory the agents are confined to
// exists and is visible to whoever is running this.
app.Services.GetRequiredService<WorkspaceSandbox>().EnsureRootExists();

// Connect the configured MCP servers before serving requests, so the tool catalogue is
// complete when the first agent runs. A server that will not start is logged and
// skipped; GET /api/v1/mcp reports what happened.
await app.Services.InitializeAgenvoryMcpAsync();

if (app.Environment.IsDevelopment())
{
    // Development only, and anonymous so the document is readable before signing in.
    app.MapOpenApi().AllowAnonymous();
}

// Before any endpoint, so a preflight is answered rather than routed. CORS also comes
// before authentication: a rejected cross-origin request must still carry the headers
// the browser needs to report why, or the dashboard sees an opaque network error.
app.UseCors(DashboardOptions.CorsPolicyName);

app.UseAuthentication();
app.UseAuthorization();

// Liveness: is this process wedged? Deliberately checks nothing external — see
// HealthChecks for why a liveness probe that touches the database turns an outage into
// a restart storm.
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = _ => false,
}).AllowAnonymous();

// Readiness: can this instance serve a request right now? This one does check
// PostgreSQL, because an API that cannot reach it will fail almost everything.
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(HealthChecks.ReadinessTag),
}).AllowAnonymous();

app.MapGet("/api/v1/ping", () => Results.Ok(new
{
    service = "Agenvory.API",
    status = "ok",
    utc = DateTimeOffset.UtcNow
}))
.WithName("Ping")
.WithSummary("Foundation smoke-test endpoint.")
.AllowAnonymous();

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

// The approvals queue: what was refused pending a human decision. Recording only —
// answering does not execute the action. See ApprovalEndpoints.
app.MapApprovalEndpoints();

// Milestone 10: live run progress for the dashboard. The Worker publishes over
// PostgreSQL NOTIFY; RunProgressBroadcaster forwards it here.
app.MapHub<RunHub>(RunHub.Route).RequireAuthorization();

// Milestone 11: signing in. Besides /health and /api/v1/ping, the only endpoints
// reachable without a token.
app.MapAuthEndpoints();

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

// `--migrate` above returns its own exit code; reaching here means the host ran and
// stopped normally.
return 0;

// Exposes the implicitly generated Program type to the integration test host.
public partial class Program;
