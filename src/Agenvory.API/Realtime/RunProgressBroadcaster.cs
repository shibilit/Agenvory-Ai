using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure.Progress;
using Microsoft.AspNetCore.SignalR;

namespace Agenvory.API.Realtime;

/// <summary>
/// Holds the PostgreSQL listener open and forwards what it hears to <see cref="RunHub"/>.
/// </summary>
/// <remarks>
/// <para>
/// The single consumer of <see cref="IRunProgressStream"/>, which is the only shape that
/// works: a channel hands each message to exactly one reader, so a second consumer would
/// quietly take half the events. It fans out to subscribers instead, one group per run.
/// </para>
/// <para>
/// Two independent loops run here — one holding the <c>LISTEN</c> connection, one draining
/// the stream — because they fail differently. The connection drops and must reconnect;
/// the drain must not stop when a single hub send fails.
/// </para>
/// </remarks>
public sealed class RunProgressBroadcaster : BackgroundService
{
    private readonly PostgresRunProgressListener _listener;
    private readonly IRunProgressStream _stream;
    private readonly IHubContext<RunHub> _hub;
    private readonly ILogger<RunProgressBroadcaster> _logger;

    public RunProgressBroadcaster(
        PostgresRunProgressListener listener,
        IRunProgressStream stream,
        IHubContext<RunHub> hub,
        ILogger<RunProgressBroadcaster> logger)
    {
        _listener = listener;
        _stream = stream;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var listening = _listener.ListenAsync(stoppingToken);
        var forwarding = ForwardAsync(stoppingToken);

        await Task.WhenAll(listening, forwarding);
    }

    private async Task ForwardAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var progress in _stream.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await _hub.Clients
                        .Group(RunHub.GroupFor(progress.RunId))
                        .SendAsync(RunHub.ProgressMethod, progress, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // One failed send is one client's missed update, not a reason to stop
                    // forwarding for everyone. Debug, because a browser tab closing
                    // mid-send is ordinary and would otherwise fill the log.
                    _logger.LogDebug(
                        ex,
                        "Could not deliver {Stage} for run {RunId}.",
                        progress.Stage, progress.RunId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
