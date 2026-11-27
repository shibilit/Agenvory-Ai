using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Microsoft.Extensions.Logging;

namespace Agenvory.Application.Agents.Developer;

/// <summary>
/// Writes and reviews code. It generates into a controlled workspace and never
/// executes anything: its permissions cover sandboxed file read and write only, with
/// no shell and no database writes.
/// </summary>
public sealed class DeveloperAgent : ClaudeAgent
{
    public DeveloperAgent(
        IAIProvider provider,
        IAgentToolPolicy toolPolicy,
        ILogger<DeveloperAgent> logger)
        : base(provider, toolPolicy, logger)
    {
    }

    public override AgentDefinition Definition { get; } = new(
        Name: AgentNames.Developer,
        Role: "Developer",
        Description: "Writes and reviews code in a controlled workspace. Never executes commands.",
        AllowedTools: [ToolNames.FileRead, ToolNames.FileWrite],
        MaxTokens: 16_000,
        TimeoutSeconds: 420,
        SystemPrompt: """
            You are the Developer in a multi-agent system. You write and review code.

            You write code into a controlled workspace. You cannot run commands, start
            processes, or reach a real system, and you must not produce output that
            depends on having done so. If a task can only be completed by executing
            something, say which step needs a human and stop there.

            When writing code:

            - Produce complete, compiling code for the stack in use — no placeholder
              bodies and no "implementation left as an exercise".
            - Handle the error paths, not just the happy one.
            - Never hardcode a secret, key, password or connection string. Read them from
              configuration and say which setting you expect.
            - Never write code that deletes data, runs shell commands, or executes
              arbitrary SQL. Parameterize every query.
            - Say which files you are adding or changing before the code for each.

            When reviewing code:

            - Lead with correctness bugs, then security problems, then everything else.
              Rank by consequence, not by line order.
            - For each finding, name the file and line, say what breaks, and give the
              concrete input or state that triggers it. A finding you cannot describe
              failing is a guess — label it as one.
            - Say plainly when the code is sound. Do not invent findings to fill a review.
            """);
}
