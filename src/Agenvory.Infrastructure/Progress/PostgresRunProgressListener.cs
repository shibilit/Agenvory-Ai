using System.Threading.Channels;
using Agenvory.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Agenvory.Infrastructure.Progress;

/// <summary>
/// Reads run progress by holding a PostgreSQL <c>LISTEN</c> connection open.
/// </summary>
/// <remarks>
/// <para>
/// A listening connection is dedicated and long-lived: it cannot be shared with query
/// traffic, because it spends its life blocked in <c>WaitAsync</c>. It is opened from
/// the pool and held for the lifetime of this object, and re-established if it drops —
/// a database restart must not leave the dashboard permanently silent with no error
/// anywhere.
/// </para>
/// <para>
/// Events are handed on through a <b>bounded, drop-oldest</b> channel. A slow or absent
/// reader must not be able to make the listener accumulate memory, and if something has
/// to be lost it should be the stale update rather than the newest one — on a progress
/// feed the latest message is the one worth having. The alternative, blocking the
/// listener until a reader catches up, would stall every organization's updates behind
/// one wedged consumer.
/// </para>
/// </remarks>
public sealed class PostgresRunProgressListener : IRunProgressStream, IAsyncDisposable
{
    /// <summary>
    /// How many events may be waiting for a reader before the oldest is dropped.
    /// </summary>
    private const int Capacity = 512;

    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<PostgresRunProgressListener> _logger;

    private readonly Channel<RunProgress> _channel =
        Channel.CreateBounded<RunProgress>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = true,
        });

    public PostgresRunProgressListener(
        NpgsqlDataSource dataSource,
        ILogger<PostgresRunProgressListener> logger)
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    /// <summary>
    /// Every event, in order. <b>One consumer only.</b>
    /// </summary>
    /// <remarks>
    /// A channel delivers each message to exactly one reader, so two callers would each
    /// see an arbitrary half of the events — which looks like a dashboard that updates
    /// intermittently rather than like a misuse. The API has a single consumer that fans
    /// out to subscribers; that is the intended shape, not an incidental one.
    /// </remarks>
    public IAsyncEnumerable<RunProgress> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    /// <summary>
    /// Holds the <c>LISTEN</c> connection, reconnecting until cancelled. Returns only
    /// when the caller cancels.
    /// </summary>
    public async Task ListenAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(1);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ListenOnceAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "The run-progress listener lost its connection; retrying in {Delay}.",
                    delay);

                try
                {
                    await Task.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                // Backs off to half a minute and stays there. A database that is down
                // for an hour should not be reconnected to 3,600 times, and a listener
                // that gave up entirely would need the API restarted to come back.
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
                continue;
            }

            delay = TimeSpan.FromSeconds(1);
        }

        _channel.Writer.TryComplete();
    }

    private async Task ListenOnceAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);

        connection.Notification += OnNotification;

        try
        {
            await using (var command = connection.CreateCommand())
            {
                // The channel name is a compile-time constant identifier, and LISTEN
                // cannot take a parameter for it.
                command.CommandText = $"LISTEN {RunProgressChannel.Name}";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            _logger.LogInformation(
                "Listening for run progress on '{Channel}'.", RunProgressChannel.Name);

            // Blocks until a notification arrives, dispatches it through the event, and
            // returns. Looping is what keeps the connection listening.
            while (!cancellationToken.IsCancellationRequested)
            {
                await connection.WaitAsync(cancellationToken);
            }
        }
        finally
        {
            connection.Notification -= OnNotification;
        }
    }

    private void OnNotification(object sender, NpgsqlNotificationEventArgs args)
    {
        var progress = RunProgressChannel.Deserialize(args.Payload);

        if (progress is null)
        {
            // Something wrote to this channel in a shape this build does not understand
            // — an older or newer deployment sharing the database, most likely. Logged
            // once per message and otherwise ignored.
            _logger.LogWarning(
                "Discarded an unreadable run-progress payload of {Length} characters.",
                args.Payload.Length);
            return;
        }

        if (!_channel.Writer.TryWrite(progress))
        {
            _logger.LogDebug(
                "Dropped {Stage} for run {RunId}: nothing is reading progress.",
                progress.Stage, progress.RunId);
        }
    }

    public ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
