using Agenvory.Application;
using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure;
using Microsoft.Extensions.Options;
using Agenvory.Infrastructure.AI.Claude;
using Agenvory.Infrastructure.Configuration;
using Agenvory.Infrastructure.Queue;
using Agenvory.Worker;

var builder = Host.CreateApplicationBuilder(args);

// Picks up the git-ignored .env for local development, the same way the API does, so
// one file configures both processes.
builder.Configuration.AddDotEnvFile(builder.Configuration);

builder.Services.AddAgenvoryApplication(builder.Configuration);
builder.Services.AddAgenvoryInfrastructure(builder.Configuration);

// A worker has no ambient tenant the way an HTTP request does: it discovers one per
// claimed run. This replaces the configured context with a settable one, which the
// processor binds before resolving anything tenant-scoped.
builder.Services.AddScoped<ITenantContext, WorkerTenantContext>();

builder.Services.AddHostedService<RunExecutionWorker>();
builder.Services.AddHostedService<AbandonedRunReaper>();

var host = builder.Build();

// The Worker is where a missing key actually bites: every claimed run fails at the
// planner. Worth saying on the way up rather than once per run.
var claudeOptions = host.Services.GetRequiredService<IOptions<ClaudeOptions>>().Value;

if (!claudeOptions.IsConfigured)
{
    host.Services.GetRequiredService<ILoggerFactory>()
        .CreateLogger("Agenvory.Worker")
        .LogWarning(
            "No Claude__ApiKey is configured. This worker will claim runs and fail " +
            "every one of them at the planning step until a key is set.");
}

// Connect MCP servers before draining the queue, so a run's agents see the full tool
// catalogue rather than whatever had connected by the time they started.
await host.Services.InitializeAgenvoryMcpAsync();

await host.RunAsync();
