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
/// <b>There is no authorization on this hub yet, and that is a real gap.</b> Until
/// Milestone 11 the whole API serves one configured organization and has no
/// authenticated principal to check, so any caller who can reach the hub can watch any
/// run id. The mitigation today is deployment — this is a localhost development API with
/// a restricted CORS origin — not code. When authentication lands, this is the first
/// place that needs an <c>[Authorize]</c> and a check that the run belongs to the
/// caller's organization.
/// </para>
/// <para>
/// Nothing a client sends here changes a run. Subscribing is the only thing it can do;
/// starting and cancelling runs stay on the HTTP endpoints, where validation and the
/// audit trail already live.
/// </para>
/// </remarks>
public sealed class RunHub : Hub
{
    /// <summary>The method name clients receive progress on.</summary>
    public const string ProgressMethod = "runProgress";

    public const string Route = "/hubs/runs";

    private readonly ILogger<RunHub> _logger;

    public RunHub(ILogger<RunHub> logger) => _logger = logger;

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
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(runId));

        _logger.LogDebug(
            "Connection {ConnectionId} is watching run {RunId}.", Context.ConnectionId, runId);
    }

    public Task Unwatch(Guid runId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupFor(runId));
}
