namespace Agenvory.Application.Interfaces;

/// <summary>
/// An agent's configuration: who it is, what it may call, and the limits it runs under.
/// </summary>
/// <param name="AllowedTools">
/// The only tools this agent may invoke. Enforced by the tool executor, not by the
/// model — an empty list means the agent reasons over what it is given and calls
/// nothing. Tool execution arrives in Milestone 6; the permission list exists now so
/// no agent is ever built without one.
/// </param>
/// <param name="Model">Null uses the configured default model.</param>
/// <param name="MaxTokens">Null uses the configured default output ceiling.</param>
/// <param name="RequiresApproval">
/// True when this agent can cause real-world side effects and a human must approve
/// before it acts.
/// </param>
public sealed record AgentDefinition(
    string Name,
    string Role,
    string Description,
    string SystemPrompt,
    IReadOnlyList<string> AllowedTools,
    string? Model = null,
    int? MaxTokens = null,
    int TimeoutSeconds = 300,
    bool RequiresApproval = false
);

/// <summary>
/// Built-in agent names. Used as route values and in task plans, so they are stable
/// identifiers rather than display strings.
/// </summary>
public static class AgentNames
{
    public const string Planner = "planner";
    public const string Researcher = "researcher";
    public const string Analyst = "analyst";
    public const string Developer = "developer";
    public const string Writer = "writer";
    public const string Reviewer = "reviewer";
    public const string Automation = "automation";

    public static readonly IReadOnlyList<string> All =
    [
        Planner, Researcher, Analyst, Developer, Writer, Reviewer, Automation
    ];
}

/// <summary>
/// Tool identifiers an agent's permission list can name. The registry of real tools
/// lands in Milestone 6; these constants keep the permission lists from drifting into
/// free-text strings before then.
/// </summary>
public static class ToolNames
{
    public const string WebSearch = "web_search";
    public const string WebFetch = "web_fetch";
    public const string FileRead = "file_read";
    public const string FileWrite = "file_write";
    public const string DatabaseQuery = "database_query";
    public const string HttpRequest = "http_request";
    public const string SendEmail = "send_email";
    public const string MemorySearch = "memory_search";
    public const string MemoryWrite = "memory_write";
}
