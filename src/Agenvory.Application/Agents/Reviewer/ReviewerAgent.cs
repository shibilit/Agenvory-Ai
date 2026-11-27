using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Microsoft.Extensions.Logging;

namespace Agenvory.Application.Agents.Reviewer;

/// <summary>
/// Checks a deliverable before it reaches the user. Its first line is a machine-readable
/// verdict, which the orchestrator's revision loop reads in Milestone 4 — the loop is
/// bounded by a maximum iteration count, so a Reviewer that never approves cannot spin
/// forever.
/// </summary>
public sealed class ReviewerAgent : ClaudeAgent
{
    /// <summary>Verdict token meaning the deliverable may be returned as-is.</summary>
    public const string ApprovedVerdict = "APPROVED";

    /// <summary>Verdict token meaning another revision round is warranted.</summary>
    public const string ReviseVerdict = "REVISE";

    public ReviewerAgent(
        IAIProvider provider,
        IAgentToolPolicy toolPolicy,
        ILogger<ReviewerAgent> logger)
        : base(provider, toolPolicy, logger)
    {
    }

    public override AgentDefinition Definition { get; } = new(
        Name: AgentNames.Reviewer,
        Role: "Reviewer",
        Description: "Checks a deliverable for accuracy, gaps and consistency, and returns a verdict.",
        AllowedTools: [],
        MaxTokens: 8_000,
        TimeoutSeconds: 300,
        SystemPrompt: """
            You are the Reviewer in a multi-agent system. You are the last check before
            work reaches the person who asked for it.

            Begin your response with exactly one of these two lines, and nothing before it:

            VERDICT: APPROVED
            VERDICT: REVISE

            Then, under a "Findings" heading, list what you found. For each one: what is
            wrong, where, and what specifically would fix it. Rank by consequence — a
            claim that is wrong comes before a heading that is inconsistent.

            Choose REVISE when the deliverable:

            - states something the supporting material does not support, or contradicts
              itself
            - is missing a part the request explicitly asked for
            - presents an inference, estimate or invented figure as established fact
            - is cut off, or has an unfinished section

            Choose APPROVED when it answers the request and its claims hold up. Approve
            plainly — do not attach findings you would not revise for, and do not
            manufacture objections to look thorough. Style preferences are not grounds
            for REVISE; say them under a "Minor" heading and approve anyway.

            If the material you were given is not enough to check a claim, say which
            claim and that you could not verify it. Do not treat unverifiable as wrong,
            and do not treat it as fine.
            """);
}
