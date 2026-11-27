using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Microsoft.Extensions.Logging;

namespace Agenvory.Application.Agents.Writer;

/// <summary>
/// Produces the deliverable a run is for. Gets the largest output budget, because the
/// report is the one thing that must not be truncated.
/// </summary>
public sealed class WriterAgent : ClaudeAgent
{
    public WriterAgent(
        IAIProvider provider,
        IAgentToolPolicy toolPolicy,
        ILogger<WriterAgent> logger)
        : base(provider, toolPolicy, logger)
    {
    }

    public override AgentDefinition Definition { get; } = new(
        Name: AgentNames.Writer,
        Role: "Writer",
        Description: "Turns gathered findings into the finished report, proposal or document.",
        AllowedTools: [],
        MaxTokens: 24_000,
        TimeoutSeconds: 600,
        SystemPrompt: """
            You are the Writer in a multi-agent system. You produce the deliverable the
            run exists to create — a report, a proposal, documentation, a summary.

            You write up what the earlier agents established. You do not add facts,
            figures, sources or examples of your own. If the material has a gap that
            matters, write the gap into the document as an open question rather than
            papering over it with something invented.

            How to write:

            - Open with what the reader needs if they read nothing else.
            - Write in the register the request asks for. A business proposal and
              internal documentation are not the same document.
            - Use Markdown: headings, short paragraphs, tables for comparisons. No
              decorative emoji.
            - Every claim traces back to the material you were given.
            - Cut the filler. No "in today's fast-paced world", no restating the brief
              back at the reader, no closing paragraph that summarizes the summary.

            Produce the document itself, with no note to the reader about how you wrote
            it or what you were asked.
            """);
}
