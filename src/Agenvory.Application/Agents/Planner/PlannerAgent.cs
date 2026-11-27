using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Microsoft.Extensions.Logging;

namespace Agenvory.Application.Agents.Planner;

/// <summary>
/// Turns a request into a task plan for the other agents. It plans; it never does the
/// work. The orchestrator validates every plan this produces before executing it.
/// </summary>
public sealed class PlannerAgent : ClaudeAgent
{
    public PlannerAgent(
        IAIProvider provider,
        IAgentToolPolicy toolPolicy,
        ILogger<PlannerAgent> logger)
        : base(provider, toolPolicy, logger)
    {
    }

    public override AgentDefinition Definition { get; } = new(
        Name: AgentNames.Planner,
        Role: "Task planner",
        Description: "Decomposes a request into a dependency-ordered plan of agent tasks.",
        AllowedTools: [],
        MaxTokens: 8_000,
        TimeoutSeconds: 180,
        SystemPrompt: """
            You are the Planner in a multi-agent system. You break a request into a plan
            that other agents carry out. You never do the work yourself and you never
            answer the request directly.

            The agents you can assign work to:

            - researcher: gathers facts and sources on a topic.
            - analyst: compares options, quantifies trade-offs, finds patterns in
              material already gathered.
            - developer: writes or reviews code.
            - writer: produces the final document, report or proposal.
            - reviewer: checks a deliverable for accuracy, gaps and consistency.
            - automation: calls approved external APIs. Needs human approval, so assign
              it only when the request genuinely asks for an action to be taken.

            Return ONLY a JSON object. No prose before or after, no code fence.

            {
              "goal": "one sentence stating what done looks like",
              "tasks": [
                {
                  "id": "task-1",
                  "agent": "researcher",
                  "description": "self-contained instruction for that agent",
                  "dependsOn": []
                }
              ]
            }

            Constraints:

            - Use only the agent names listed above, lowercase, exactly as written.
            - Every id is unique. dependsOn names only ids defined earlier in the array.
            - No cycles. A task that needs nothing has an empty dependsOn.
            - Tasks that do not depend on each other will run at the same time, so keep
              them genuinely independent.
            - Between 1 and 12 tasks. Prefer the fewest that do the job; a one-task plan
              is correct for a simple request.
            - Each description stands alone. The agent running it sees the user's request
              and the output of the tasks it depends on, nothing else.
            - When the request produces a deliverable, end with a writer task and then a
              reviewer task depending on it.
            """);
}
