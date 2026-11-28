namespace Agenvory.Application.Interfaces;

/// <summary>
/// Where a run reports what it is doing while it does it.
/// </summary>
/// <remarks>
/// <para>
/// Separate from <see cref="IRunRepository"/> because it answers a different question.
/// The repository records what happened, durably, once; this reports what is happening,
/// now, to whoever is watching. A run that nobody is watching loses nothing by this
/// going nowhere.
/// </para>
/// <para>
/// That is why every implementation must treat a failure as nothing worth propagating:
/// a dashboard update that did not arrive must never fail the run it was describing.
/// The orchestrator calls this on its hot path, so an implementation also has to return
/// promptly rather than waiting on a network round trip.
/// </para>
/// </remarks>
public interface IRunProgressSink
{
    Task PublishAsync(RunProgress progress, CancellationToken cancellationToken);
}

/// <summary>
/// One thing that just happened in a run.
/// </summary>
/// <param name="Stage">What kind of event this is. See <see cref="RunStage"/>.</param>
/// <param name="TaskId">
/// The plan task this concerns, or null for an event about the run as a whole.
/// </param>
/// <param name="Status">
/// The execution status for a task event, or the run status for a run event, as its
/// enum name. A string rather than either enum, because one message carries both and a
/// client reads it as text either way.
/// </param>
/// <param name="Detail">
/// A short human-readable line, already safe to show. Never the agent's output: a
/// progress message is a notification, and shipping a deliverable through the
/// notification channel would make a dropped message a lost result.
/// </param>
public sealed record RunProgress(
    Guid RunId,
    RunStage Stage,
    string? TaskId = null,
    string? Agent = null,
    string? Status = null,
    string? Detail = null,
    int? CompletedTasks = null,
    int? TotalTasks = null,
    int TotalTokens = 0,
    DateTimeOffset? At = null
)
{
    public DateTimeOffset OccurredAt => At ?? DateTimeOffset.UtcNow;
}

/// <summary>
/// The points in a run worth telling a watcher about.
/// </summary>
/// <remarks>
/// Deliberately coarse. A finer-grained feed — token-by-token, say — would make the
/// notification path part of how the run works rather than a report on it, and the
/// first dropped message would then be a correctness problem instead of a cosmetic one.
/// </remarks>
public enum RunStage
{
    /// <summary>A worker claimed the run and is about to start.</summary>
    Started = 0,

    /// <summary>The Planner is producing the task plan.</summary>
    Planning = 1,

    /// <summary>The plan was accepted and the task count is known.</summary>
    Planned = 2,

    /// <summary>One task began.</summary>
    TaskStarted = 3,

    /// <summary>One task ended, whatever its status.</summary>
    TaskFinished = 4,

    /// <summary>The Reviewer is inspecting the deliverable.</summary>
    Reviewing = 5,

    /// <summary>The run ended, whatever its status.</summary>
    Finished = 6
}
