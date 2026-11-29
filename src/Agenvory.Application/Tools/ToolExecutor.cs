using System.Diagnostics;
using System.Text.Json;
using Json.Schema;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Agenvory.Application.Interfaces;

namespace Agenvory.Application.Tools;

/// <inheritdoc cref="IToolExecutor"/>
public sealed class ToolExecutor : IToolExecutor
{
    private readonly IToolRegistry _registry;

    /// <summary>
    /// Optional: where a refused approval-gated call is written down. Null simply means
    /// nothing is recorded — the refusal itself does not depend on it.
    /// </summary>
    private readonly IApprovalService? _approvals;
    private readonly IToolExecutionRecorder _recorder;
    private readonly ToolOptions _options;
    private readonly ILogger<ToolExecutor> _logger;

    public ToolExecutor(
        IToolRegistry registry,
        IToolExecutionRecorder recorder,
        IOptions<ToolOptions> options,
        ILogger<ToolExecutor> logger,
        IApprovalService? approvals = null)
    {
        _registry = registry;
        _recorder = recorder;
        _options = options.Value;
        _logger = logger;
        _approvals = approvals;
    }

    /// <summary>
    /// Writes a refused call to the approvals queue. Never throws.
    /// </summary>
    /// <remarks>
    /// The caller is already refusing this call; failing it a second time because the
    /// queue entry could not be written helps nobody, and the refusal is in
    /// <c>tool_executions</c> regardless.
    /// </remarks>
    private async Task RequestApprovalAsync(
        ToolInvocation invocation,
        ITool tool,
        CancellationToken cancellationToken)
    {
        if (_approvals is null || invocation.RunId is null)
        {
            // No run id means no run to attach the request to — the playground and the
            // single-completion endpoint. There is nothing for an operator to approve
            // in a call that belongs to no run.
            return;
        }

        try
        {
            await _approvals.RequestAsync(
                new NewApprovalRequest(
                    RunId: invocation.RunId.Value,
                    ToolName: tool.Name,
                    AgentName: invocation.AgentName,
                    ActionDescription: tool.Description,
                    ActionPayload: invocation.InputJson),
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Could not queue an approval request for {ToolName} on run {RunId}.",
                tool.Name, invocation.RunId);
        }
    }

    public async Task<ToolInvocationResult> ExecuteAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        var stopwatch = Stopwatch.StartNew();

        var result = await GateAndRunAsync(invocation, stopwatch, cancellationToken);

        // Recorded whether it ran, was refused, or failed. A denied call is exactly
        // what an audit trail needs to show, so recording is not conditional on
        // success — and a recording failure must not turn into a tool failure.
        try
        {
            await _recorder.RecordAsync(invocation, result, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex, "Failed to record the tool execution for {ToolName}.", invocation.ToolName);
        }

        return result;
    }

    private async Task<ToolInvocationResult> GateAndRunAsync(
        ToolInvocation invocation,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        // 1. Permission. Checked against the calling agent's own list, before the input
        //    is even parsed: an agent that may not call a tool gets no further.
        if (!invocation.AllowedTools.Contains(invocation.ToolName, StringComparer.OrdinalIgnoreCase))
        {
            return Denied(
                invocation, stopwatch,
                $"The {invocation.AgentName ?? "calling"} agent does not have permission to " +
                $"call '{invocation.ToolName}'.");
        }

        if (!_registry.TryGet(invocation.ToolName, out var tool) || tool is null)
        {
            return Denied(
                invocation, stopwatch,
                $"No tool named '{invocation.ToolName}' is registered.");
        }

        // 2. Human approval. A tool that can affect the outside world is refused rather
        //    than run unsupervised — and the request is written to the approvals queue
        //    so an operator can see what was blocked and decide on it.
        //
        //    The decision does not come back here. Acting on an approval means pausing
        //    the run at this call and resuming after the answer, which needs the
        //    orchestrator's state persisted; until that exists, approving records a
        //    judgement rather than authorizing anything. The message says so, because a
        //    model told "ask a human" would otherwise wait for something that is not
        //    coming.
        if (tool.RequiresApproval && !_options.AllowUnapprovedSensitiveTools)
        {
            await RequestApprovalAsync(invocation, tool, cancellationToken);

            return Denied(
                invocation, stopwatch,
                $"'{tool.Name}' can affect things outside this system, so it needs a " +
                "person to approve it. The call was not executed and will not be " +
                "retried automatically; the request has been added to the approvals " +
                "queue. Carry on without this tool and say in your output what you " +
                "would have done.");
        }

        // 3. Input validation against the tool's own schema.
        var validation = ValidateInput(tool, invocation.InputJson);

        if (validation is not null)
        {
            return Denied(invocation, stopwatch, validation);
        }

        // 4. Execute, bounded by the per-call timeout.
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(_options.ToolTimeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeout.Token);

        try
        {
            var execution = tool.ExecuteAsync(
                new ToolInput(invocation.InputJson, invocation.RunId, invocation.AgentName),
                linked.Token);

            // The deadline is enforced here rather than left to the tool. A tool that
            // ignores its cancellation token — third-party code, or an MCP server on
            // the other side of a socket — would otherwise make the timeout advisory,
            // and an advisory bound is not a bound. We cannot kill the work, but we can
            // stop waiting for it.
            var finished = await Task.WhenAny(
                execution, Task.Delay(Timeout.Infinite, linked.Token));

            if (finished != execution)
            {
                stopwatch.Stop();

                // Observe whatever the abandoned call eventually does, so a later
                // failure inside it is logged rather than surfacing as an unobserved
                // task exception.
                Abandon(execution, tool.Name);

                cancellationToken.ThrowIfCancellationRequested();

                _logger.LogWarning(
                    "Tool {ToolName} exceeded its {TimeoutSeconds}s limit and was abandoned; " +
                    "it may still be running.",
                    tool.Name, _options.ToolTimeoutSeconds);

                return Failed(
                    invocation, tool.Name, stopwatch,
                    $"The tool exceeded its {_options.ToolTimeoutSeconds}s limit.");
            }

            var output = await execution;

            stopwatch.Stop();

            var truncated = Truncate(output.Json, _options.MaxOutputCharacters);

            _logger.LogInformation(
                "Tool {ToolName} called by {AgentName} on run {RunId} finished in " +
                "{DurationMs}ms (error: {IsError}).",
                tool.Name, invocation.AgentName ?? "(none)", invocation.RunId,
                stopwatch.ElapsedMilliseconds, output.IsError);

            return new ToolInvocationResult(
                invocation.ToolUseId, tool.Name, truncated, output.IsError,
                Denied: false, output.FailureReason, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run was cancelled by its caller; that is not a tool failure.
            throw;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();

            return Failed(
                invocation, tool.Name, stopwatch,
                $"The tool exceeded its {_options.ToolTimeoutSeconds}s limit.");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            // A tool throwing must not kill the run. The model is told the call failed
            // so it can try something else.
            _logger.LogError(
                ex, "Tool {ToolName} threw while executing for {AgentName}.",
                tool.Name, invocation.AgentName ?? "(none)");

            return Failed(invocation, tool.Name, stopwatch, $"The tool failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Returns null when the input is valid, or a message naming what is wrong.
    /// </summary>
    private static string? ValidateInput(ITool tool, string inputJson)
    {
        JsonDocument input;

        try
        {
            input = JsonDocument.Parse(string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson);
        }
        catch (JsonException ex)
        {
            return $"The tool input is not valid JSON: {ex.Message}";
        }

        using var _ = input;

        JsonSchema schema;

        try
        {
            schema = JsonSchema.FromText(tool.InputSchema);
        }
        catch (JsonException ex)
        {
            // Our own schema is malformed — a bug here, not bad model output.
            return $"The schema for '{tool.Name}' could not be read: {ex.Message}";
        }

        var evaluation = schema.Evaluate(input.RootElement, new EvaluationOptions
        {
            OutputFormat = OutputFormat.List,
        });

        if (evaluation.IsValid)
        {
            return null;
        }

        // The list format flattens nested results into Details, each carrying the
        // instance path it failed at — which is what makes the message actionable for
        // the model, rather than just "invalid".
        var problems = (evaluation.Details ?? [])
            .Where(detail => detail.Errors is { Count: > 0 })
            .SelectMany(detail => detail.Errors!.Select(error =>
                $"{(detail.InstanceLocation.ToString() is { Length: > 0 } path ? path : "(root)")}: {error.Value}"))
            .Distinct()
            .Take(5)
            .ToList();

        return problems.Count == 0
            ? $"The input does not match the schema for '{tool.Name}'."
            : $"The input does not match the schema for '{tool.Name}': {string.Join("; ", problems)}";
    }

    private ToolInvocationResult Denied(
        ToolInvocation invocation,
        Stopwatch stopwatch,
        string reason)
    {
        stopwatch.Stop();

        _logger.LogWarning(
            "Tool call to {ToolName} by {AgentName} on run {RunId} was refused: {Reason}",
            invocation.ToolName, invocation.AgentName ?? "(none)", invocation.RunId, reason);

        return new ToolInvocationResult(
            invocation.ToolUseId,
            invocation.ToolName,
            ErrorJson(reason),
            IsError: true,
            Denied: true,
            reason,
            stopwatch.ElapsedMilliseconds);
    }

    private static ToolInvocationResult Failed(
        ToolInvocation invocation,
        string toolName,
        Stopwatch stopwatch,
        string reason) =>
        new(
            invocation.ToolUseId, toolName, ErrorJson(reason),
            IsError: true, Denied: false, reason, stopwatch.ElapsedMilliseconds);

    /// <summary>
    /// Keeps watching a call we stopped waiting for, so its eventual outcome is logged
    /// instead of disappearing.
    /// </summary>
    private void Abandon(Task<ToolOutput> execution, string toolName) =>
        _ = execution.ContinueWith(
            completed =>
            {
                if (completed.IsFaulted)
                {
                    _logger.LogWarning(
                        completed.Exception,
                        "Abandoned call to {ToolName} later failed.", toolName);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static string ErrorJson(string reason) =>
        $"{{\"error\":{JsonSerializer.Serialize(reason)}}}";

    private static string Truncate(string json, int maxCharacters)
    {
        if (json.Length <= maxCharacters)
        {
            return json;
        }

        // Said plainly in the payload rather than cut silently, so the model knows it
        // is looking at part of the answer.
        return JsonSerializer.Serialize(new
        {
            truncated = true,
            characters = json.Length,
            limit = maxCharacters,
            content = json[..maxCharacters],
        });
    }
}
