using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agenvory.Application.Orchestration;

/// <summary>
/// Pulls a <see cref="TaskPlan"/> out of the Planner's raw reply.
/// </summary>
/// <remarks>
/// The Planner is told to return bare JSON, but a model is not a parser guarantee: it
/// may wrap the object in a code fence or add a sentence of preamble. Rather than fail
/// a usable plan on formatting, this extracts the first balanced JSON object. It does
/// not make the plan trustworthy — <see cref="TaskPlanValidator"/> still has to pass it.
/// </remarks>
public static class TaskPlanParser
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static PlanParseResult Parse(string? modelOutput)
    {
        if (string.IsNullOrWhiteSpace(modelOutput))
        {
            return PlanParseResult.Failed("The planner returned no output.");
        }

        var json = ExtractJsonObject(modelOutput);

        if (json is null)
        {
            return PlanParseResult.Failed(
                "The planner's reply contains no JSON object. " +
                $"First 200 characters: {Excerpt(modelOutput)}");
        }

        try
        {
            var document = JsonSerializer.Deserialize<PlanDocument>(json, Options);

            if (document is null)
            {
                return PlanParseResult.Failed("The planner's JSON deserialized to null.");
            }

            var tasks = (document.Tasks ?? [])
                .Select(task => new PlanTask(
                    Id: (task.Id ?? string.Empty).Trim(),
                    Agent: (task.Agent ?? string.Empty).Trim().ToLowerInvariant(),
                    Description: (task.Description ?? string.Empty).Trim(),
                    DependsOn: (task.DependsOn ?? [])
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Select(id => id.Trim())
                        .ToList()))
                .ToList();

            return PlanParseResult.Succeeded(
                new TaskPlan((document.Goal ?? string.Empty).Trim(), tasks));
        }
        catch (JsonException ex)
        {
            return PlanParseResult.Failed(
                $"The planner's JSON could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Returns the first balanced <c>{...}</c> run, ignoring braces inside strings.
    /// Counting braces rather than taking first-to-last means trailing prose after the
    /// object does not drag unbalanced text into the parse.
    /// </summary>
    private static string? ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');

        if (start < 0)
        {
            return null;
        }

        var depth = 0;
        var inString = false;
        var escaped = false;

        for (var i = start; i < text.Length; i++)
        {
            var character = text[i];

            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (character == '\\' && inString)
            {
                escaped = true;
                continue;
            }

            if (character == '"')
            {
                inString = !inString;
                continue;
            }

            if (inString)
            {
                continue;
            }

            switch (character)
            {
                case '{':
                    depth++;
                    break;

                case '}':
                    depth--;

                    if (depth == 0)
                    {
                        return text[start..(i + 1)];
                    }

                    break;
            }
        }

        // Unbalanced: usually a reply truncated at the token ceiling.
        return null;
    }

    private static string Excerpt(string text) =>
        text.Length <= 200 ? text : text[..200];

    private sealed class PlanDocument
    {
        public string? Goal { get; set; }

        public List<TaskDocument>? Tasks { get; set; }
    }

    private sealed class TaskDocument
    {
        public string? Id { get; set; }

        public string? Agent { get; set; }

        public string? Description { get; set; }

        [JsonPropertyName("dependsOn")]
        public List<string>? DependsOn { get; set; }
    }
}

public sealed record PlanParseResult(bool Success, TaskPlan? Plan, string? Error)
{
    public static PlanParseResult Succeeded(TaskPlan plan) => new(true, plan, null);

    public static PlanParseResult Failed(string error) => new(false, null, error);
}
