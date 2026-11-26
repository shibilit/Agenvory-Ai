using System.ComponentModel.DataAnnotations;

namespace Agenvory.Application.Tools;

/// <summary>
/// Limits on tool execution. Bound from the <c>Tools</c> configuration section.
/// </summary>
public sealed class ToolOptions
{
    public const string SectionName = "Tools";

    /// <summary>
    /// How many tool calls one agent turn may make. The tool-use loop is a model
    /// deciding to call again, so without a ceiling a single turn can run indefinitely.
    /// </summary>
    [Range(1, 50)]
    public int MaxToolCallsPerTurn { get; set; } = 10;

    /// <summary>Wall-clock ceiling for a single tool call.</summary>
    [Range(1, 300)]
    public int ToolTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Largest tool result handed back to the model. A tool that returns a huge payload
    /// would otherwise consume the context window and the token budget in one call.
    /// </summary>
    [Range(1_000, 500_000)]
    public int MaxOutputCharacters { get; set; } = 50_000;

    /// <summary>
    /// Escape hatch for running approval-gated tools without an approval. Off, and it
    /// stays off until the approval workflow exists — turning it on lets an agent cause
    /// real-world effects unsupervised.
    /// </summary>
    public bool AllowUnapprovedSensitiveTools { get; set; }
}
