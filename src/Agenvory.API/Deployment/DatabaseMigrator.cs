using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Agenvory.API.Deployment;

/// <summary>
/// Applies pending EF migrations and exits. Invoked as <c>Agenvory.API --migrate</c>.
/// </summary>
/// <remarks>
/// <para>
/// A separate step on purpose, not something the API does on the way up. A schema change
/// is the single most dangerous thing a deployment does: it is rarely reversible, it can
/// lock tables, and it must happen exactly once. Making it a side effect of a process
/// starting means it races every other replica, runs again on every restart loop, and
/// happens at the moment nobody is watching. As its own step it either succeeds before
/// anything else starts, or the deployment stops with a non-zero exit and an intact
/// database.
/// </para>
/// <para>
/// In compose this is the <c>migrator</c> service the API and Worker wait on with
/// <c>service_completed_successfully</c>. Elsewhere it is an init container, a job, or a
/// command somebody runs. All of those are the same shape: run to completion, then start
/// the application.
/// </para>
/// </remarks>
public static class DatabaseMigrator
{
    public const string Flag = "--migrate";

    public static bool Requested(string[] args) =>
        args.Contains(Flag, StringComparer.OrdinalIgnoreCase);

    /// <returns>0 when the schema is up to date, 1 when it could not be made so.</returns>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        try
        {
            var pending = (await context.Database.GetPendingMigrationsAsync()).ToList();

            if (pending.Count == 0)
            {
                logger.LogInformation("The database schema is already up to date.");
                return 0;
            }

            logger.LogInformation(
                "Applying {Count} migration(s): {Migrations}",
                pending.Count, string.Join(", ", pending));

            await context.Database.MigrateAsync();

            logger.LogInformation("Migrations applied.");
            return 0;
        }
        catch (Exception ex)
        {
            // Non-zero, loudly. A migrator that fails quietly lets the deployment carry
            // on and start an application against a schema it does not match, which
            // surfaces later as inexplicable query errors rather than as a failed
            // deploy.
            logger.LogCritical(ex, "Could not apply migrations. The deployment should stop.");
            return 1;
        }
    }
}
