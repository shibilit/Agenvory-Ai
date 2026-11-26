namespace Agenvory.Application.Tools;

/// <summary>
/// One capability an agent can invoke. Implementations live in Infrastructure, because
/// a tool is where this system touches the outside world.
/// </summary>
/// <remarks>
/// A tool must assume its input is hostile. The input was produced by a model, which
/// may itself have been steered by a web page or a document the model read. Validating
/// against <see cref="InputSchema"/> proves the shape, never the intent — a path that
/// parses as a string can still point outside the sandbox.
/// </remarks>
public interface ITool
{
    /// <summary>Stable identifier, matching a constant in <c>ToolNames</c>.</summary>
    string Name { get; }

    /// <summary>What the tool does, written for the model that has to decide to call it.</summary>
    string Description { get; }

    /// <summary>
    /// JSON Schema for the input object. Every invocation is validated against this
    /// before the tool runs.
    /// </summary>
    string InputSchema { get; }

    /// <summary>
    /// True when a call can cause effects outside this system and a human must approve
    /// it first.
    /// </summary>
    bool RequiresApproval { get; }

    Task<ToolOutput> ExecuteAsync(ToolInput input, CancellationToken cancellationToken);
}

/// <summary>The validated input for one tool call.</summary>
/// <param name="Json">The raw input object as JSON, already schema-validated.</param>
public sealed record ToolInput(string Json, Guid? RunId = null, string? AgentName = null);

/// <summary>
/// What a tool produced.
/// </summary>
/// <param name="Json">
/// The result as JSON. It goes back to the model as data, so it is never interpreted as
/// an instruction.
/// </param>
/// <param name="IsError">
/// True when the tool could not do what was asked. The model is told, so it can try
/// something else rather than carrying on as though the call worked.
/// </param>
public sealed record ToolOutput(string Json, bool IsError = false, string? FailureReason = null)
{
    public static ToolOutput Success(string json) => new(json);

    public static ToolOutput Failure(string reason) =>
        new($"{{\"error\":{System.Text.Json.JsonSerializer.Serialize(reason)}}}", true, reason);
}
