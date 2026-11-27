using System.ComponentModel.DataAnnotations;

namespace Agenvory.Infrastructure.Queue;

/// <summary>
/// How the background worker polls and how long a claim is good for. Bound from the
/// <c>Worker</c> configuration section.
/// </summary>
public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>
    /// How long to wait before polling again when the queue was empty. Short enough to
    /// feel responsive, long enough not to hammer the database while idle.
    /// </summary>
    [Range(100, 60_000)]
    public int IdlePollMilliseconds { get; set; } = 1_000;

    /// <summary>
    /// How long a claim is honoured before the run is treated as abandoned.
    /// </summary>
    /// <remarks>
    /// Must comfortably exceed the orchestrator's own run timeout. Set it shorter and a
    /// healthy run gets reclaimed while it is still working, which would execute the
    /// same request twice.
    /// </remarks>
    [Range(60, 14_400)]
    public int LeaseSeconds { get; set; } = 3_600;

    /// <summary>How often to look for abandoned claims.</summary>
    [Range(10, 3_600)]
    public int RecoveryIntervalSeconds { get; set; } = 60;

    /// <summary>
    /// How many times a run may be claimed before it is failed outright.
    /// </summary>
    /// <remarks>
    /// Recovery exists for a worker that died, but a run that kills its worker every
    /// time would otherwise be retried forever. After this many attempts it is marked
    /// Failed with the reason, which is a visible outcome rather than a silent loop.
    /// </remarks>
    [Range(1, 10)]
    public int MaxAttempts { get; set; } = 3;

    /// <summary>
    /// How often a running job checks whether cancellation has been asked for.
    /// </summary>
    [Range(1, 300)]
    public int CancellationPollSeconds { get; set; } = 5;
}
