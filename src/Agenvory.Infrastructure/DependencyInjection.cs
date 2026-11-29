using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Application.Tools;
using Agenvory.Infrastructure.AI;
using Agenvory.Infrastructure.AI.Claude;
using Agenvory.Infrastructure.Mcp;
using Agenvory.Application.Auth;
using Agenvory.Infrastructure.Approvals;
using Agenvory.Infrastructure.Identity;
using Agenvory.Infrastructure.Memories;
using Agenvory.Infrastructure.Persistence;
using Agenvory.Infrastructure.Progress;
using Agenvory.Infrastructure.Queue;
using Agenvory.Infrastructure.Repositories;
using Agenvory.Infrastructure.Tools;
using Anthropic;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Agenvory.Infrastructure;

/// <summary>
/// The Infrastructure composition root. API and Worker call this; neither knows which
/// concrete types satisfy the Application interfaces.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Configuration key for the PostgreSQL connection string.
    /// </summary>
    public const string ConnectionStringName = "Postgres";

    public static IServiceCollection AddAgenvoryInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddClaudeProvider(configuration);
        services.AddAgenvoryPersistence(configuration);
        services.AddAgenvoryTools(configuration);

        return services;
    }

    private static IServiceCollection AddClaudeProvider(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<ClaudeOptions>()
            .Bind(configuration.GetSection(ClaudeOptions.SectionName))
            .ValidateDataAnnotations()
            // Still validated at startup -- a malformed Model or Effort is a boot error
            // rather than a surprise 400 later. What is no longer fatal is a missing
            // ApiKey: everything except the model calls themselves works without one,
            // and refusing to boot meant nobody could even sign in. See ClaudeOptions.
            .ValidateOnStart();

        services.AddSingleton(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<ClaudeOptions>>().Value;

            return new AnthropicClient
            {
                ApiKey = options.ApiKey,
                Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
                MaxRetries = options.MaxRetries,
            };
        });

        // Scoped, not singleton: the usage tracker it writes through now holds a
        // database context.
        services.AddScoped<IAIProvider, ClaudeProvider>();

        return services;
    }

    private static IServiceCollection AddAgenvoryPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // ITenantContext is deliberately NOT registered here. Each composition root
        // declares its own: the API resolves the organization from the caller's
        // validated token, the Worker binds it per run from the claimed row. Leaving a
        // default here would mean a host that forgot to register one silently served a
        // single hardcoded organization instead of failing to start.

        var connectionString = configuration.GetConnectionString(ConnectionStringName);

        services.AddDbContext<AppDbContext>(options =>
        {
            // The migrations history table keeps EF Core's default name. The
            // design-time factory and this registration must agree on it, or
            // `dotnet ef database update` and the running application would read
            // different histories and the app would try to re-apply every migration.
            options.UseNpgsql(connectionString);

            // Maps PascalCase names to snake_case tables and columns, matching
            // docs/database.sql and ordinary PostgreSQL convention.
            options.UseSnakeCaseNamingConvention();
        });

        services.AddScoped<IToolExecutionRecorder, DatabaseToolExecutionRecorder>();
        services.AddScoped<IRunRepository, RunRepository>();
        services.AddScoped<IUsageRepository, UsageRepository>();
        services.AddScoped<IUsageTracker, DatabaseUsageTracker>();
        services.AddScoped<IRunQueue, PostgresRunQueue>();

        services.AddOptions<MemoryOptions>()
            .Bind(configuration.GetSection(MemoryOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddScoped<IMemoryService, PostgresMemoryService>();

        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddScoped<IUserDirectory, EfUserDirectory>();
        services.AddScoped<IRefreshTokenStore, EfRefreshTokenStore>();
        services.AddScoped<AuthenticationService>();
        services.AddScoped<IApprovalService, EfApprovalService>();

        services.AddAgenvoryRunDispatcher(configuration);

        // Run progress travels between processes over PostgreSQL LISTEN/NOTIFY: the
        // Worker publishes, the API listens. Both halves are registered in both hosts
        // because the registration is shared, and neither costs anything unused — the
        // publisher opens a connection only when a run reports, and the listener only
        // when something calls ListenAsync, which only the API does.
        services.AddSingleton<IRunProgressSink, PostgresRunProgressPublisher>();
        services.AddSingleton<PostgresRunProgressListener>();
        services.AddSingleton<IRunProgressStream>(serviceProvider =>
            serviceProvider.GetRequiredService<PostgresRunProgressListener>());

        return services;
    }

    /// <summary>
    /// The cross-tenant half of the queue: claiming work and recovering it.
    /// </summary>
    /// <remarks>
    /// Given its own connection source rather than <c>AppDbContext</c>, because these
    /// statements must see every organization's runs and the context exists to stop
    /// exactly that.
    /// </remarks>
    private static IServiceCollection AddAgenvoryRunDispatcher(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<WorkerOptions>()
            .Bind(configuration.GetSection(WorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(_ =>
            NpgsqlDataSource.Create(
                configuration.GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException(
                    $"No '{ConnectionStringName}' connection string is configured.")));

        services.AddSingleton<IRunDispatcher, PostgresRunDispatcher>();
        services.AddSingleton<RunProcessor>();

        return services;
    }

    private static IServiceCollection AddAgenvoryTools(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<ToolOptions>()
            .Bind(configuration.GetSection(ToolOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<WorkspaceOptions>()
            .Bind(configuration.GetSection(WorkspaceOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<WorkspaceSandbox>();

        // The tools themselves. Adding one here is the only registration needed —
        // the registry builds its definitions from whatever is registered, and an
        // agent reaches it only if its permission list names it.
        services.AddSingleton<ITool, FileReadTool>();
        services.AddSingleton<ITool, FileWriteTool>();

        // Scoped, unlike the file tools: these reach the database through the memory
        // service, and the organization a write lands in comes from the scope's
        // ITenantContext. A singleton tool would have to make its own scope, where the
        // tenant is unset -- which is how a memory ends up in the wrong organization, or
        // more likely how the write throws.
        services.AddScoped<ITool, MemorySearchTool>();
        services.AddScoped<ITool, MemoryWriteTool>();

        services.AddAgenvoryMcp(configuration);

        // Scoped, because a scoped tool is now registered and a singleton registry cannot
        // hold one. Rebuilding its lookup per scope is a dictionary of a dozen entries;
        // the MCP tool source stays a singleton, so discovered tools are still discovered
        // once per connection rather than once per request.
        services.AddScoped<IToolRegistry, ToolRegistry>();

        // Scoped: the recorder it writes through holds a database context.
        services.AddScoped<IToolExecutor, ToolExecutor>();

        return services;
    }

    private static IServiceCollection AddAgenvoryMcp(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<McpOptions>()
            .Bind(configuration.GetSection(McpOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // One catalogue, registered as itself and as a tool source: the registry picks
        // up its tools once InitializeAsync has connected the servers.
        services.AddSingleton<McpToolCatalog>();
        services.AddSingleton<IToolSource>(
            provider => provider.GetRequiredService<McpToolCatalog>());

        // Replaces Application's declared-tools-only default, so a configured grant can
        // reach an agent that has no way to name an MCP tool in code.
        services.AddSingleton<IAgentToolPolicy, ConfiguredAgentToolPolicy>();

        return services;
    }

    /// <summary>
    /// Connects the configured MCP servers. Call this once at startup, before serving
    /// requests, so the tool catalogue is complete when the first agent runs.
    /// </summary>
    /// <remarks>
    /// Separate from registration because connecting is asynchronous and can fail. A
    /// server that will not start is logged and skipped; the application still boots,
    /// and <c>GET /api/v1/mcp</c> reports what happened.
    /// </remarks>
    public static Task InitializeAgenvoryMcpAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.GetRequiredService<McpToolCatalog>().InitializeAsync(cancellationToken);
    }
}

