using Agenvory.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Agenvory.Infrastructure.Queue;

/// <inheritdoc cref="IRunDispatcher"/>
/// <remarks>
/// Works directly against a connection rather than through <c>AppDbContext</c>. These
/// statements must see every tenant's runs, and the context exists to make that
/// impossible — so rather than bypassing its query filter, this type never holds one.
/// </remarks>
public sealed class PostgresRunDispatcher : IRunDispatcher
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly WorkerOptions _options;
    private readonly ILogger<PostgresRunDispatcher> _logger;

    public PostgresRunDispatcher(
        NpgsqlDataSource dataSource,
        IOptions<WorkerOptions> options,
        ILogger<PostgresRunDispatcher> logger)
    {
        _dataSource = dataSource;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Claims the oldest queued run.
    /// </summary>
    /// <remarks>
    /// <c>FOR UPDATE SKIP LOCKED</c> is what makes the claim safe when several workers
    /// poll at once: each skips the rows another has locked instead of blocking on them
    /// or racing for the same one. The update and the select are one statement, so a
    /// run cannot be read as queued and then claimed by someone else before the write.
    /// </remarks>
    public async Task<ClaimedRun?> ClaimNextAsync(
        string workerId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerId);

        const string sql = """
            UPDATE agent_runs
            SET status = 'Running',
                claimed_at = now(),
                claimed_by = @workerId,
                attempt_count = attempt_count + 1,
                started_at = COALESCE(started_at, now())
            WHERE id = (
                SELECT id
                FROM agent_runs
                WHERE status = 'Queued'
                  AND cancel_requested = FALSE
                  AND attempt_count < @maxAttempts
                ORDER BY created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            RETURNING id, organization_id, user_input, attempt_count
            """;

        await using var command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("workerId", workerId);
        command.Parameters.AddWithValue("maxAttempts", _options.MaxAttempts);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var claimed = new ClaimedRun(
            RunId: reader.GetGuid(0),
            OrganizationId: reader.GetGuid(1),
            UserInput: reader.GetString(2),
            Attempt: reader.GetInt32(3));

        _logger.LogInformation(
            "Worker {WorkerId} claimed run {RunId} for organization {OrganizationId} " +
            "(attempt {Attempt}).",
            workerId, claimed.RunId, claimed.OrganizationId, claimed.Attempt);

        return claimed;
    }

    public async Task<int> RecoverAbandonedAsync(CancellationToken cancellationToken)
    {
        // Two statements because the outcomes differ: a run with attempts left goes
        // back to the queue, one without is failed. Recovery exists for a worker that
        // died, but a run that kills its worker every time would otherwise be retried
        // forever — so it ends as a visible failure rather than a silent loop.
        const string requeue = """
            UPDATE agent_runs
            SET status = 'Queued',
                claimed_at = NULL,
                claimed_by = NULL
            WHERE status = 'Running'
              AND claimed_at IS NOT NULL
              AND claimed_at < now() - make_interval(secs => @leaseSeconds)
              AND attempt_count < @maxAttempts
            """;

        const string fail = """
            UPDATE agent_runs
            SET status = 'Failed',
                claimed_at = NULL,
                claimed_by = NULL,
                completed_at = now(),
                failure_reason = 'Abandoned after ' || attempt_count ||
                    ' attempt(s); the worker holding it stopped responding.'
            WHERE status = 'Running'
              AND claimed_at IS NOT NULL
              AND claimed_at < now() - make_interval(secs => @leaseSeconds)
              AND attempt_count >= @maxAttempts
            """;

        var requeued = await ExecuteAsync(requeue, cancellationToken);
        var failed = await ExecuteAsync(fail, cancellationToken);

        if (requeued + failed > 0)
        {
            _logger.LogWarning(
                "Recovered {Requeued} abandoned run(s) to the queue and failed {Failed} " +
                "that had used up their attempts.",
                requeued, failed);
        }

        return requeued + failed;
    }

    private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("leaseSeconds", (double)_options.LeaseSeconds);
        command.Parameters.AddWithValue("maxAttempts", _options.MaxAttempts);

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
