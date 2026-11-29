using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Agenvory.API.Deployment;

/// <summary>
/// Liveness and readiness, which are different questions.
/// </summary>
/// <remarks>
/// <para>
/// <b>Liveness</b> asks whether the process is wedged and should be killed. It must not
/// touch a dependency: if PostgreSQL goes down and liveness checks it, every replica
/// fails its probe and the orchestrator restarts all of them — turning a database
/// outage into a restart storm that keeps the application down after the database comes
/// back.
/// </para>
/// <para>
/// <b>Readiness</b> asks whether this instance can serve a request right now. That one
/// does check the database, because an API that cannot reach PostgreSQL will fail
/// almost everything it is asked, and should be taken out of the load balancer until it
/// can.
/// </para>
/// </remarks>
public static class HealthChecks
{
    public const string ReadinessTag = "ready";

    public static IServiceCollection AddAgenvoryHealthChecks(this IServiceCollection services)
    {
        services
            .AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(
                "postgres",
                failureStatus: HealthStatus.Unhealthy,
                tags: [ReadinessTag]);

        return services;
    }
}

/// <summary>
/// Can this instance reach its database?
/// </summary>
/// <remarks>
/// <c>CanConnectAsync</c>, not a query against a table. The question is whether the
/// connection works, and a probe that reads application data would start failing for
/// reasons that have nothing to do with health — an empty table, a slow index, a schema
/// mid-migration.
/// </remarks>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly AppDbContext _context;

    public DatabaseHealthCheck(AppDbContext context) => _context = context;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy("PostgreSQL is reachable.")
                : HealthCheckResult.Unhealthy("PostgreSQL did not accept a connection.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL could not be reached.", ex);
        }
    }
}
