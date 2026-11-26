namespace Agenvory.Application.Interfaces;

/// <summary>
/// Model-provider abstraction. Infrastructure supplies the Claude implementation;
/// the Application layer never depends on a concrete vendor SDK.
/// </summary>
public interface IAIProvider
{
    Task<AIResponse> GenerateAsync(
        AIRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// One model call. <paramref name="Model"/> and <paramref name="MaxTokens"/> may be
/// left null to use the configured defaults, so a caller that does not care about
/// model selection does not have to know one.
/// </summary>
/// <param name="AllowedTools">
/// The tools the caller may use. Only these are offered to the model, and the executor
/// re-checks the same list before running anything — the model decides what to ask for,
/// the executor decides what may run. Empty or null means no tools, which keeps the
/// call a single round trip.
/// </param>
public sealed record AIRequest(
    string SystemPrompt,
    string UserMessage,
    string? Model = null,
    int? MaxTokens = null,
    Guid? RunId = null,
    string? AgentName = null,
    IReadOnlyList<string>? AllowedTools = null
);

/// <summary>
/// The model's reply.
/// </summary>
/// <param name="StopReason">
/// Why generation ended: <c>end_turn</c>, <c>max_tokens</c>, <c>tool_use</c>,
/// <c>refusal</c> and so on. Callers must check this before trusting
/// <paramref name="Content"/> — on a refusal the content is an explanation, not an
/// answer, and on <c>max_tokens</c> it is cut off mid-thought.
/// </param>
/// <param name="ToolCalls">
/// How many tools were executed before the model produced this answer. Above zero
/// means the reply rests on tool output.
/// </param>
/// <param name="ModelCalls">
/// How many requests were sent to the model. One per tool-use round trip plus the
/// final answer, so a run's cost is not one call's cost.
/// </param>
public sealed record AIResponse(
    string Content,
    int InputTokens,
    int OutputTokens,
    string Model,
    string? StopReason = null,
    bool IsRefusal = false,
    int ToolCalls = 0,
    int ModelCalls = 1
);
