using Agenvory.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Agenvory.Infrastructure.Progress;

/// <summary>
/// Publishes run progress with PostgreSQL <c>NOTIFY</c>.
/// </summary>
/// <remarks>
/// <para>
/// No Redis, no broker. PostgreSQL is already a hard dependency of this system, and the
/// run row already <i>is</i> the job — adding a message broker so a browser can show a
/// spinner would be a new thing to deploy, monitor and lose messages in, for a feature
/// that is cosmetic by design.
/// </para>
/// <para>
/// <c>NOTIFY</c> is not durable: an event published while no listener is connected is
/// gone. That is acceptable here precisely because the durable record is
/// <c>agent_runs</c>, which the client re-reads on connect. It would not be acceptable
/// for anything a run's correctness depended on, which is why
/// <see cref="RunProgress.Detail"/> carries a notification line and never an agent's
/// output.
/// </para>
/// <para>
/// Cross-tenant, like the dispatcher and for the same reason: it works against an
/// <see cref="NpgsqlDataSource"/> directly rather than holding a tenant-filtered
/// <c>AppDbContext</c>. There is nothing to filter — the run id is the subject, and the
/// API decides who may hear about it.
/// </para>
/// </remarks>
public sealed class PostgresRunProgressPublisher : IRunProgressSink
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<PostgresRunProgressPublisher> _logger;

    public PostgresRunProgressPublisher(
        NpgsqlDataSource dataSource,
        ILogger<PostgresRunProgressPublisher> logger)
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    public async Task PublishAsync(RunProgress progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        // pg_notify rather than the NOTIFY statement, because NOTIFY takes a literal
        // channel and payload — it cannot be parameterized, and building that string
        // would mean concatenating a payload into SQL.
        await using var command = _dataSource.CreateCommand(
            "SELECT pg_notify($1, $2)");

        command.Parameters.Add(new NpgsqlParameter { Value = RunProgressChannel.Name });
        command.Parameters.Add(
            new NpgsqlParameter { Value = RunProgressChannel.Serialize(progress) });

        await command.ExecuteNonQueryAsync(cancellationToken);

        _logger.LogTrace(
            "Published {Stage} for run {RunId}.", progress.Stage, progress.RunId);
    }
}
