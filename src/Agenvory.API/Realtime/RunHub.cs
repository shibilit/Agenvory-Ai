using Agenvory.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Agenvory.API.Realtime;

/// <summary>
/// The hub a dashboard subscribes to for live run progress.
/// </summary>
/// <remarks>
/// <para>
/// One group per run, so a client watching one run is not sent every other run's
/// traffic. The group name is derived here rather than taken from the caller — see
/// <see cref="GroupFor"/>.
/// </para>
/// <para>
/// Authenticated, and that is not enough on its own: a run id is a guid a caller could
/// have seen anywhere, so <see cref="Watch"/> also checks the run belongs to the
/// caller's organization before joining them to its group. Without that second check
/// any signed-in user of any tenant could subscribe to any run id they could name, and
/// progress would carry task descriptions straight out of someone else's work.
/// </para>
/// <para>
/// Nothing a client sends here changes a run. Subscribing is the only thing it can do;
/// starting and cancelling runs stay on the HTTP endpoints, where validation and the
/// audit trail already live.
/// </para>
/// </remarks>
[Authorize]
public sealed class RunHub : Hub
{
    /// <summary>The method name clients receive progress on.</summary>
    public const string ProgressMethod = "runProgress";

    public const string Route = "/hubs/runs";

    private readonly IRunRepository _runs;
    private readonly ILogger<RunHub> _logger;

    public RunHub(IRunRepository runs, ILogger<RunHub> logger)
    {
        _runs = runs;
        _logger = logger;
    }

    /// <summary>
    /// The group carrying one run's progress.
    /// </summary>
    /// <remarks>
    /// Built from a parsed <see cref="Guid"/>, never from caller-supplied text. A client
    /// that could name its own group could join the group another feature later uses for
    /// something it should not see.
    /// </remarks>
    public static string GroupFor(Guid runId) => $"run:{runId}";

    /// <summary>Starts sending this connection one run's progress.</summary>
    /// <remarks>
    /// The client still fetches the run over HTTP after subscribing. Progress is lossy
    /// by design, and anything that happened before the subscription was never sent —
    /// so the HTTP read is what makes the view correct, and this only keeps it current.
    /// </remarks>
    public async Task Watch(Guid runId)
    {
        // Read through the tenant-filtered repository, so a run belonging to another
        // organization comes back null and is indistinguishable from one that does not
        // exist -- the same answer GET /api/v1/runs/{id} gives, for the same reason.
        if (await _runs.FindAsync(runId, Context.ConnectionAborted) is null)
        {
            _logger.LogWarning(
                "Connection {ConnectionId} asked to watch run {RunId}, which it cannot see.",
                Context.ConnectionId, runId);

            throw new HubException("No such run.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(runId));

        _logger.LogDebug(
            "Connection {ConnectionId} is watching run {RunId}.", Context.ConnectionId, runId);
    }

    public Task Unwatch(Guid runId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(runId));
}
