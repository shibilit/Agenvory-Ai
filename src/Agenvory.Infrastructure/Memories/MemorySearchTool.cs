using System.Text.Json;
using System.Text.Json.Serialization;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Application.Tools;

namespace Agenvory.Infrastructure.Memories;

/// <summary>
/// Searches this organization's stored memories. Read-only by construction: it has no
/// code path that writes, deletes or expires anything.
/// </summary>
/// <remarks>
/// Recall already puts the best matches for the run's request into every agent's prompt.
/// This tool is for the follow-up question that prompt cannot anticipate — an agent part
/// way through a task that needs to know what was decided about one particular supplier.
/// </remarks>
public sealed class MemorySearchTool : ITool
{
    private readonly IMemoryService _memory;

    public MemorySearchTool(IMemoryService memory) => _memory = memory;

    public string Name => ToolNames.MemorySearch;

    public string Description =>
        "Search this organization's long-term memory for facts recorded in earlier work. " +
        "Returns matching memories ranked by relevance, each with the date it was stored " +
        "and where it came from. A memory marked as written by an agent was not confirmed " +
        "by a person: treat it as a lead to verify, not as established fact. Returns an " +
        "empty list when nothing matches, which means this organization has not recorded " +
        "anything on the subject — not that the subject is settled.";

    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "query": {
              "type": "string",
              "description": "What to look for. Plain words; phrases may be quoted.",
              "minLength": 1,
              "maxLength": 2000
            },
            "category": {
              "type": "string",
              "description": "Optional. Restricts the search to one category.",
              "maxLength": 100
            },
            "limit": {
              "type": "integer",
              "description": "Optional. Most memories to return.",
              "minimum": 1,
              "maximum": 25
            }
          },
          "required": ["query"],
          "additionalProperties": false
        }
        """;

    public bool RequiresApproval => false;

    public async Task<ToolOutput> ExecuteAsync(
        ToolInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        var request = JsonSerializer.Deserialize<SearchRequest>(
            input.Json, JsonSerializerOptions.Web);

        if (string.IsNullOrWhiteSpace(request?.Query))
        {
            return ToolOutput.Failure("A search query is required.");
        }

        var matches = await _memory.RecallAsync(
            new MemoryQuery(request.Query, request.Category, request.Limit),
            cancellationToken);

        var payload = new SearchResult(
            matches.Count,
            matches.Select(m => new MemoryResult(
                m.Memory.Id,
                m.Memory.Content,
                m.Memory.Category,
                // The enum name, not a sentence. A tool result is structured data the
                // model reads alongside the prompt's own explanation of what the sources
                // mean, so repeating the prose here would only be a second wording to
                // keep in step with the first.
                m.Memory.Source.ToString(),
                m.Memory.CreatedAt,
                Math.Round(m.Rank, 6))).ToList());

        return ToolOutput.Success(
            JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
    }

    private sealed record SearchRequest(string? Query, string? Category, int? Limit);

    private sealed record SearchResult(int Count, IReadOnlyList<MemoryResult> Matches);

    private sealed record MemoryResult(
        Guid Id,
        string Content,
        string? Category,
        string Source,
        DateTimeOffset CreatedAt,
        [property: JsonPropertyName("rank")] double Rank
    );
}
