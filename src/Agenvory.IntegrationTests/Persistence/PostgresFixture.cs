using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Agenvory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// Creates a throwaway database on the local PostgreSQL and applies the migrations to
/// it, so these tests check the real schema rather than a provider that only pretends
/// to be one.
/// </summary>
/// <remarks>
/// Uses its own database, never the development one, so a test run cannot delete work.
/// When PostgreSQL is not reachable the tests that depend on it are reported as
/// skipped, not passed: a skipped test is visible in the run summary, whereas silently
/// passing would claim verification that never happened.
/// </remarks>
public sealed class PostgresFixture : IAsyncLifetime
{
    private const string DefaultAdminConnection =
        "Host=localhost;Port=5432;Database=postgres;Username=agenvory_user;Password=";

    public const string TestDatabaseName = "agenvory_test";

    /// <summary>Null when PostgreSQL could not be reached.</summary>
    public string? ConnectionString { get; private set; }

    public string? SkipReason { get; private set; }

    public bool Available => ConnectionString is not null;

    /// <summary>
    /// When set, an unreachable PostgreSQL is a test failure rather than a skip.
    /// </summary>
    /// <remarks>
    /// Skipping is right on a developer's machine: not everyone has Docker running, and
    /// a suite that cannot be run at all is a suite nobody runs. It is wrong in CI,
    /// where a green build that quietly skipped every database test is worse than a red
    /// one — it reports verification that never happened. The pipeline sets this.
    /// </remarks>
    public const string RequirePostgresVariable = "AGENVORY_REQUIRE_POSTGRES";

    private static bool PostgresIsRequired =>
        Environment.GetEnvironmentVariable(RequirePostgresVariable) is "1" or "true";

    /// <summary>
    /// Records why the database tests cannot run — or throws, when this environment
    /// said they must.
    /// </summary>
    private void CannotRun(string reason)
    {
        if (PostgresIsRequired)
        {
            throw new InvalidOperationException(
                $"{RequirePostgresVariable} is set, so PostgreSQL must be reachable. {reason}");
        }

        SkipReason = reason;
    }

    public async Task InitializeAsync()
    {
        var adminConnection = BuildAdminConnectionString();

        if (adminConnection is null)
        {
            CannotRun(
                "No PostgreSQL connection string. Set ConnectionStrings__Postgres in .env " +
                "and run: docker compose up -d postgres");
            return;
        }

        try
        {
            await EnsureTestDatabaseAsync(adminConnection);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            CannotRun(
                $"PostgreSQL is not reachable ({ex.GetType().Name}: {ex.Message}). " +
                "Start it with: docker compose up -d postgres");
            return;
        }

        var builder = new NpgsqlConnectionStringBuilder(adminConnection)
        {
            Database = TestDatabaseName,
        };

        ConnectionString = builder.ConnectionString;

        await using var context = CreateContext(Organization.DefaultOrganizationId);
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// A context scoped to one organization, so tenant isolation can be tested by
    /// writing as one tenant and reading as another.
    /// </summary>
    public AppDbContext CreateContext(Guid organizationId)
    {
        if (ConnectionString is null)
        {
            throw new InvalidOperationException(
                "PostgreSQL is not available; check Available before creating a context.");
        }

        var builder = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention();

        // Set AGENVORY_TEST_SQL=1 to see the SQL a failing test actually sent.
        if (Environment.GetEnvironmentVariable("AGENVORY_TEST_SQL") == "1")
        {
            builder.LogTo(Console.WriteLine, Microsoft.Extensions.Logging.LogLevel.Information)
                .EnableSensitiveDataLogging();
        }

        return new AppDbContext(builder.Options, new FixedTenantContext(organizationId));
    }

    /// <summary>Removes every row this test class wrote, leaving the schema in place.</summary>
    public async Task ResetAsync()
    {
        await using var context = CreateContext(Organization.DefaultOrganizationId);

        // Truncate rather than delete: faster, and it resets nothing we depend on.
        // organizations is left alone so the seeded default row survives.
        await context.Database.ExecuteSqlRawAsync(
            """
            TRUNCATE TABLE usage_records, tool_executions, agent_executions, approvals,
                           agent_runs, messages, conversations, memories,
                           agent_tools, agents, tools, organization_members
            RESTART IDENTITY CASCADE;
            """);
    }

    public async Task EnsureOrganizationAsync(Guid organizationId, string name)
    {
        await using var context = CreateContext(organizationId);

        if (await context.Organizations.AnyAsync(o => o.Id == organizationId))
        {
            return;
        }

        context.Organizations.Add(new Organization { Id = organizationId, Name = name });
        await context.SaveChangesAsync();
    }

    private static string? BuildAdminConnectionString()
    {
        // Prefer the developer's own connection string so the test database lands on the
        // same server, with the same credentials, as the development one.
        var configured =
            Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? Environment.GetEnvironmentVariable("AGENVORY_DESIGN_TIME_CONNECTION")
            ?? ReadConnectionStringFromDotEnv();

        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        // Connect to the maintenance database to create the test one.
        return new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres",
            Timeout = 5,
        }.ConnectionString;
    }

    private static string? ReadConnectionStringFromDotEnv()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 8 && directory is not null; depth++)
        {
            var candidate = Path.Combine(directory.FullName, ".env");

            if (File.Exists(candidate))
            {
                foreach (var line in File.ReadLines(candidate))
                {
                    var trimmed = line.Trim();

                    if (trimmed.StartsWith("ConnectionStrings__Postgres=", StringComparison.Ordinal))
                    {
                        return trimmed["ConnectionStrings__Postgres=".Length..].Trim();
                    }
                }
            }

            directory = directory.Parent;
        }

        return null;
    }

    /// <summary>
    /// Drops and recreates the test database, then the caller migrates it.
    /// </summary>
    /// <remarks>
    /// Recreated every run rather than reused. A leftover database carries the schema
    /// and migration history of whatever code last touched it, and after a migration is
    /// regenerated that history no longer matches — the run then fails with "relation
    /// already exists" and looks like a code fault. A second spent recreating the
    /// database buys a schema that is always the one the tests are checking.
    /// </remarks>
    private static async Task EnsureTestDatabaseAsync(string adminConnection)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();

        // The database name is a constant in this file, never caller input, so it
        // cannot be parameterized and does not need to be. FORCE disconnects any
        // session left open by a previous run.
        await using var drop = new NpgsqlCommand(
            $"DROP DATABASE IF EXISTS \"{TestDatabaseName}\" WITH (FORCE)", connection);

        await drop.ExecuteNonQueryAsync();

        await using var create = new NpgsqlCommand(
            $"CREATE DATABASE \"{TestDatabaseName}\"", connection);

        await create.ExecuteNonQueryAsync();
    }

    private sealed class FixedTenantContext : ITenantContext
    {
        public FixedTenantContext(Guid organizationId) => OrganizationId = organizationId;

        public Guid OrganizationId { get; }
    }
}
