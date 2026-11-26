using Agenvory.Application.Interfaces;
using Agenvory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Agenvory.Infrastructure.Persistence;

/// <summary>
/// Lets the EF Core tools build the context without starting the application.
/// </summary>
/// <remarks>
/// Adding or scripting a migration should not depend on a reachable database, a valid
/// Claude API key, or the API host booting. This factory supplies only what the model
/// needs: a Npgsql provider for the SQL dialect and a fixed tenant for the query
/// filters. The connection string comes from <c>AGENVORY_DESIGN_TIME_CONNECTION</c>
/// when set, so <c>dotnet ef database update</c> can also be run directly against a
/// specific database.
/// </remarks>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string ConnectionVariable = "AGENVORY_DESIGN_TIME_CONNECTION";

    private const string PlaceholderConnection =
        "Host=localhost;Port=5432;Database=agenvory_db;Username=agenvory_user;Password=design-time";

    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable(ConnectionVariable) ?? PlaceholderConnection;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        return new AppDbContext(options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public Guid OrganizationId => Organization.DefaultOrganizationId;
    }
}
