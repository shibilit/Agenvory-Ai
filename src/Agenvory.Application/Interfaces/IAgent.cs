namespace Agenvory.Application.Interfaces;

/// <summary>
/// The single execution contract every specialized agent implements.
/// </summary>
public interface IAgent
{
    string Name { get; }

    string Role { get; }

    /// <summary>
    /// What this agent is, what it may call, and the limits it runs under.
    /// </summary>
    AgentDefinition Definition { get; }

    Task<AgentResult> ExecuteAsync(
        AgentContext context,
        CancellationToken cancellationToken);
}

/// <summary>
/// Everything one agent turn gets to see.
/// </summary>
/// <param name="PreviousResults">
/// Output from earlier agents in the same run. This is untrusted data: it was produced
/// by a model, possibly from web content, and may contain text shaped like
/// instructions. Agents are told to treat it as data only.
/// </param>
/// <param name="RecalledMemories">
/// Facts recalled from this organization's memory, best match first, already bounded by
/// <c>MemoryOptions</c>. Untrusted for the same reason and more: a memory written by an
/// agent may have originated in a web page read weeks ago, and unlike prior results it
/// outlives the run it came from. Each one is rendered with its provenance so the model
/// can weigh an operator-curated fact differently from something an agent inferred.
/// </param>
public sealed record AgentContext(
    Guid RunId,
    string UserRequest,
    string PreviousResults = "",
    IReadOnlyDictionary<string, string>? SharedData = null,
    IReadOnlyList<StoredMemory>? RecalledMemories = null)
{
    public static AgentContext ForRequest(string userRequest, Guid? runId = null) =>
        new(runId ?? Guid.NewGuid(), userRequest);
}

/// <summary>
/// One agent turn's outcome, including what it cost.
/// </summary>
/// <param name="Success">
/// False when the model declined, the reply was truncated, or the call failed.
/// A truncated reply counts as a failure: passing a half-finished analysis downstream
/// as though it were complete is worse than reporting the failure. The partial text is
/// still returned in <paramref name="Output"/> so a caller can inspect it.
/// </param>
public sealed record AgentResult(
    string AgentName,
    string Output,
    bool Success,
    string? FailureReason = null,
    AgentFailure Failure = AgentFailure.None,
    bool Retryable = false,
    int InputTokens = 0,
    int OutputTokens = 0,
    string? Model = null,
    long DurationMs = 0,
    string? StopReason = null
);

/// <summary>
/// Why an agent turn did not produce usable output. The orchestrator branches on this:
/// a refusal will not change on a retry, whereas a timeout or a provider fault may.
/// </summary>
public enum AgentFailure
{
    None = 0,

    /// <summary>A safety classifier declined the request.</summary>
    Refused,

    /// <summary>The reply hit the output ceiling and is incomplete.</summary>
    Truncated,

    /// <summary>The call succeeded but returned nothing.</summary>
    EmptyOutput,

    /// <summary>The turn exceeded the agent's own time limit.</summary>
    TimedOut,

    /// <summary>The model could not be reached, or rejected the call.</summary>
    ProviderError
}
