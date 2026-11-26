using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Persistence;

namespace Agenvory.Infrastructure.Tools;

/// <summary>
/// Writes every tool call to <c>tool_executions</c>.
/// </summary>
public sealed class DatabaseToolExecutionRecorder : IToolExecutionRecorder
{
    private readonly AppDbContext _context;
    private readonly ITenantContext _tenant;

    public DatabaseToolExecutionRecorder(AppDbContext context, ITenantContext tenant)
    {
        _context = context;
        _tenant = tenant;
    }

    public async Task RecordAsync(
        ToolInvocation invocation,
        ToolInvocationResult result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(result);

        _context.ToolExecutions.Add(new ToolExecution
        {
            OrganizationId = _tenant.OrganizationId,
            AgentRunId = invocation.RunId,
            AgentName = invocation.AgentName,
            ToolUseId = invocation.ToolUseId,
            ToolName = invocation.ToolName,
            // The input is recorded as the model sent it, before any interpretation —
            // which is what makes the trail worth having when a call is disputed.
            InputJson = NormalizeJson(invocation.InputJson),
            OutputJson = NormalizeJson(result.OutputJson),
            Status = result.IsError ? ExecutionStatus.Failed : ExecutionStatus.Completed,
            Denied = result.Denied,
            FailureReason = result.FailureReason,
            DurationMs = result.DurationMs,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The columns are JSONB, so anything that is not valid JSON has to be wrapped
    /// rather than rejected — losing the audit record would be the worse outcome.
    /// </summary>
    private static string? NormalizeJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(value);
            return value;
        }
        catch (System.Text.Json.JsonException)
        {
            return System.Text.Json.JsonSerializer.Serialize(new { raw = value });
        }
    }
}
