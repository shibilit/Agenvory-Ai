using System.ComponentModel.DataAnnotations;

namespace Agenvory.Application.Orchestration;

/// <summary>
/// The limits a run executes under. Bound from the <c>Orchestrator</c> configuration
/// section and validated at startup.
/// </summary>
/// <remarks>
/// Every one of these exists to stop a loop. A multi-agent run is a model deciding
/// what other models do next; without ceilings on task count, retries, review rounds,
/// tokens and wall-clock time, a single request can spend without bound.
/// </remarks>
public sealed class OrchestratorOptions
{
    public const string SectionName = "Orchestrator";

    /// <summary>
    /// Largest plan accepted. A plan asking for more is rejected rather than trimmed —
    /// silently dropping steps would produce a deliverable missing part of the request.
    /// </summary>
    [Range(1, 50)]
    public int MaxTasks { get; set; } = 12;

    /// <summary>
    /// How many tasks may run at once. Independent tasks are parallel by design; this
    /// caps the fan-out so one run cannot exhaust the API rate limit on its own.
    /// </summary>
    [Range(1, 16)]
    public int MaxParallelTasks { get; set; } = 4;

    /// <summary>
    /// Extra attempts for a task that failed retryably (timeout, provider fault,
    /// truncation). A refusal is never retried: the identical request will be declined
    /// again.
    /// </summary>
    [Range(0, 5)]
    public int MaxRetriesPerTask { get; set; } = 1;

    /// <summary>
    /// How many times the Reviewer may send work back for revision. Zero runs the
    /// Reviewer but acts on nothing it says.
    /// </summary>
    [Range(0, 5)]
    public int MaxReviewIterations { get; set; } = 2;

    /// <summary>
    /// Combined input and output tokens one run may spend. Checked before each task
    /// starts, so the run stops at the ceiling instead of discovering it afterwards.
    /// </summary>
    [Range(10_000, 10_000_000)]
    public int TotalTokenBudget { get; set; } = 500_000;

    /// <summary>
    /// Wall-clock ceiling for the whole run, planning included.
    /// </summary>
    [Range(60, 7200)]
    public int RunTimeoutSeconds { get; set; } = 1_800;
}
