using System.ComponentModel.DataAnnotations;

namespace Agenvory.Infrastructure.AI.Claude;

/// <summary>
/// Bound from the <c>Claude</c> configuration section. Supply these as environment
/// variables (<c>Claude__ApiKey</c>, <c>Claude__Model</c>, ...) or user secrets.
/// Never commit a key and never put one in appsettings.json.
/// </summary>
public sealed class ClaudeOptions
{
    public const string SectionName = "Claude";

    /// <summary>
    /// The Anthropic API key. Optional at startup.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This was <c>[Required]</c> with <c>ValidateOnStart</c> from Milestone 2, when
    /// calling Claude was the only thing the API did and refusing to boot without a key
    /// was the honest behaviour. It stopped being honest somewhere around Milestone 11:
    /// the same process now serves authentication, the dashboard, memory, the tool
    /// catalogue and the run history, none of which need a key — so a missing one left
    /// nobody able to even sign up, which is how this was found.
    /// </para>
    /// <para>
    /// A missing key now disables the AI, not the application. The absence is reported
    /// loudly at startup and by <see cref="IsConfigured"/>, and a call that needs a key
    /// fails with a message that says exactly which setting is missing. What is not
    /// acceptable is the quiet version: a blank key reaching Anthropic and coming back
    /// as a puzzling 401.
    /// </para>
    /// </remarks>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Whether this deployment can actually reach Claude.
    /// </summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>
    /// Default model for agents that do not pick one. Claude Opus 5.5 is the current
    /// default model; override per agent once agents have their own configuration.
    /// </summary>
    [Required(AllowEmptyStrings = false)]
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>
    /// Output ceiling per call. Deliberately not small: hitting the cap truncates the
    /// answer mid-thought and costs a whole retry. Values above ~32k need streaming to
    /// stay inside HTTP timeouts, which arrives with the streaming work in M10.
    /// </summary>
    [Range(256, 32_000)]
    public int MaxTokens { get; set; } = 16_000;

    /// <summary>
    /// How hard the model works: low, medium, high, xhigh, max. Agent planning and
    /// review are intelligence-sensitive, so this defaults to high rather than the
    /// model's own default of medium. Lower it for cheap, high-volume agents.
    /// </summary>
    // Required as well as pattern-matched: RegularExpression treats an empty string as
    // valid, which would let a blank Claude__Effort through and silently fall back.
    [Required(AllowEmptyStrings = false, ErrorMessage =
        "Claude__Effort must be one of: low, medium, high, xhigh, max.")]
    [RegularExpression("^(low|medium|high|xhigh|max)$", ErrorMessage =
        "Claude__Effort must be one of: low, medium, high, xhigh, max.")]
    public string Effort { get; set; } = "high";

    /// <summary>
    /// Per-request timeout. Agent turns at high effort can legitimately run minutes,
    /// so this is generous; the orchestrator's own limits are the real guard rail.
    /// </summary>
    [Range(10, 3600)]
    public int TimeoutSeconds { get; set; } = 600;

    /// <summary>
    /// SDK-level retries for 429, 5xx and connection faults. Note that wall-clock time
    /// can reach TimeoutSeconds x (MaxRetries + 1).
    /// </summary>
    [Range(0, 5)]
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Server-side refusal fallback. When a safety classifier declines a request, the
    /// API re-serves it on a fallback model inside the same call instead of returning
    /// nothing. On by default; turn it off to see raw refusals.
    /// </summary>
    public bool EnableRefusalFallback { get; set; } = true;
}
