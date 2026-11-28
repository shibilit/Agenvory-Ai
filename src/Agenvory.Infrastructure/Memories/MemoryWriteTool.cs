using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Application.Tools;
using Agenvory.Domain.Enums;
using Microsoft.Extensions.Options;

namespace Agenvory.Infrastructure.Memories;

/// <summary>
/// Records a fact an agent concluded, so a later run can recall it.
/// </summary>
/// <remarks>
/// <para>
/// Refused unless <c>Memory:AllowAgentWrites</c> is on, and it is off by default. This is
/// the one tool in the system whose output becomes input to future prompts, which changes
/// what a prompt injection is worth: text that talks an agent into writing a memory buys
/// standing influence over every later run in that organization, long after the web page
/// it came from is forgotten. A configuration switch keeps that off until an operator
/// decides otherwise.
/// </para>
/// <para>
/// The switch rather than <see cref="ITool.RequiresApproval"/>, deliberately. Approval is
/// for effects outside this system, and the approval workflow does not exist yet — so
/// declaring this tool approval-gated would mean a tool that is refused on every call and
/// is therefore not a feature. A default-off switch an operator can turn on, with every
/// write carrying <see cref="MemorySource.Agent"/> and its run id, is a control that
/// actually works today: what an agent wrote is identifiable, deletable, and labelled
/// unverified wherever it is recalled.
/// </para>
/// </remarks>
public sealed class MemoryWriteTool : ITool
{
    private readonly IMemoryService _memory;
    private readonly MemoryOptions _options;

    public MemoryWriteTool(IMemoryService memory, IOptions<MemoryOptions> options)
    {
        _memory = memory;
        _options = options.Value;
    }

    public string Name => ToolNames.MemoryWrite;

    public string Description =>
        "Record a durable fact in this organization's long-term memory, so later runs can " +
        "recall it. Use it for a conclusion that stays true beyond this run — a decision, " +
        "a constraint, a figure that was verified. Do not use it for working notes, for " +
        "the contents of this run's deliverable, or for anything you have not confirmed. " +
        "Give an expiry for a fact that will go stale. Writes are attributed to you and " +
        "are shown as unverified when recalled.";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "content": {
              "type": "string",
              "description": "The fact, stated so it makes sense on its own months later.",
              "minLength": 3,
              "maxLength": 10000
            },
            "category": {
              "type": "string",
              "description": "Optional. A short grouping label, e.g. 'pricing' or 'competitors'.",
              "maxLength": 100
            },
            "expiresInDays": {
              "type": "integer",
              "description": "Optional. Stop recalling this after so many days.",
              "minimum": 1,
              "maximum": 3650
            }
          },
          "required": ["content"],
          "additionalProperties": false
        }
        """;

    public bool RequiresApproval => false;

    public async Task<ToolOutput> ExecuteAsync(
        ToolInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (!_options.AllowAgentWrites)
        {
            // A plain refusal with the reason, not an exception: the model is told why,
            // so it reports the fact in its output instead of retrying the call.
            return ToolOutput.Failure(
                "Writing to memory is disabled in this deployment. Include anything worth " +
                "keeping in your output instead, so a person can decide whether to record it.");
        }

        var request = JsonSerializer.Deserialize<WriteRequest>(
            input.Json, JsonSerializerOptions.Web);

        if (string.IsNullOrWhiteSpace(request?.Content))
        {
            return ToolOutput.Failure("A memory must have content.");
        }

        try
        {
            var stored = await _memory.RememberAsync(
                new NewMemory(
                    Content: request.Content,
                    Category: request.Category,
                    // Not taken from the tool input. An agent naming its own provenance
                    // is the whole point of recording provenance, missed.
                    Source: MemorySource.Agent,
                    CreatedByRunId: input.RunId,
                    ExpiresAt: request.ExpiresInDays is > 0
                        ? DateTimeOffset.UtcNow.AddDays(request.ExpiresInDays.Value)
                        : null),
                cancellationToken);

            return ToolOutput.Success(JsonSerializer.Serialize(
                new WriteResult(stored.Id, stored.Category, stored.ExpiresAt),
                JsonSerializerOptions.Web));
        }
        catch (ArgumentException ex)
        {
            // Length and JSON validity are decided by the service. Reporting the message
            // lets the model shorten the content and call again.
            return ToolOutput.Failure(ex.Message);
        }
    }

    private sealed record WriteRequest(string? Content, string? Category, int? ExpiresInDays);

    private sealed record WriteResult(Guid Id, string? Category, DateTimeOffset? ExpiresAt);
}
