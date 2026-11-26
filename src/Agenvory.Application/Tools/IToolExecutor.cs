namespace Agenvory.Application.Tools;

/// <summary>
/// The single gate every tool call passes through: permission, then schema validation,
/// then execution, then the audit record.
/// </summary>
/// <remarks>
/// Nothing may call <see cref="ITool.ExecuteAsync"/> directly. The order matters — a
/// call is refused before its input is parsed, and recorded whether it ran or not,
/// because a denied call is exactly what an audit trail needs to show.
/// </remarks>
public interface IToolExecutor
{
    Task<ToolInvocationResult> ExecuteAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken);
}

/// <summary>
/// A tool call Claude asked for.
/// </summary>
/// <param name="ToolUseId">
/// Claude's id for this call. Every <c>tool_use</c> must come back with a
/// <c>tool_result</c> carrying the same id, or the API rejects the next request.
/// </param>
/// <param name="AllowedTools">
/// The calling agent's permission list. Checked here rather than trusted from whatever
/// was advertised to the model: the model decides what to ask for, this decides what
/// may run.
/// </param>
public sealed record ToolInvocation(
    string ToolUseId,
    string ToolName,
    string InputJson,
    IReadOnlyList<string> AllowedTools,
    Guid? RunId = null,
    string? AgentName = null
);

/// <param name="Denied">
/// True when the call was refused before it ran — unknown tool, missing permission,
/// invalid input, or approval required. Distinguished from an execution failure because
/// the two mean different things to whoever reads the audit log.
/// </param>
public sealed record ToolInvocationResult(
    string ToolUseId,
    string ToolName,
    string OutputJson,
    bool IsError,
    bool Denied = false,
    string? FailureReason = null,
    long DurationMs = 0
);

/// <summary>
/// Writes the audit record for a tool call. Implemented in Infrastructure against
/// <c>tool_executions</c>.
/// </summary>
public interface IToolExecutionRecorder
{
    Task RecordAsync(
        ToolInvocation invocation,
        ToolInvocationResult result,
        CancellationToken cancellationToken);
}
