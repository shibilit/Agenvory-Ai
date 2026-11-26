using Agenvory.Application.Interfaces;

namespace Agenvory.UnitTests.Fakes;

/// <summary>
/// A scriptable <see cref="IAgent"/>. Lets an orchestrator test say exactly what each
/// agent returns on each call, and records what it was asked.
/// </summary>
public sealed class StubAgent : IAgent
{
    private readonly Queue<AgentResult> _scripted = new();
    private Func<AgentContext, AgentResult>? _responder;

    public StubAgent(string name)
    {
        Definition = new AgentDefinition(
            Name: name,
            Role: name,
            Description: $"Stub {name}.",
            SystemPrompt: $"You are the stub {name}. This prompt is long enough to be real.",
            AllowedTools: []);
    }

    public AgentDefinition Definition { get; }

    public string Name => Definition.Name;

    public string Role => Definition.Role;

    /// <summary>Every context this agent was called with, in order.</summary>
    public List<AgentContext> Calls { get; } = [];

    public int CallCount => Calls.Count;

    /// <summary>Simulates a slow agent so run-level deadlines can be exercised.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Queues one response, consumed by the next call in order.</summary>
    public StubAgent Then(AgentResult result)
    {
        _scripted.Enqueue(result);
        return this;
    }

    public StubAgent ThenSucceeds(string output, int inputTokens = 10, int outputTokens = 20) =>
        Then(Success(output, inputTokens, outputTokens));

    public StubAgent ThenFails(
        AgentFailure failure, bool retryable, string reason = "stub failure") =>
        Then(Failure(failure, retryable, reason));

    /// <summary>Sets the response used once the queue is empty.</summary>
    public StubAgent Always(Func<AgentContext, AgentResult> responder)
    {
        _responder = responder;
        return this;
    }

    public AgentResult Success(string output, int inputTokens = 10, int outputTokens = 20) =>
        new(Name, output, true,
            InputTokens: inputTokens, OutputTokens: outputTokens, Model: "claude-opus-5-5");

    public AgentResult Failure(AgentFailure failure, bool retryable, string reason) =>
        new(Name, string.Empty, false,
            FailureReason: reason, Failure: failure, Retryable: retryable,
            InputTokens: 5, OutputTokens: 0, Model: "claude-opus-5-5");

    public async Task<AgentResult> ExecuteAsync(
        AgentContext context,
        CancellationToken cancellationToken)
    {
        Calls.Add(context);

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (_scripted.Count > 0)
        {
            return _scripted.Dequeue();
        }

        return _responder?.Invoke(context) ?? Success($"output of {Name}");
    }
}
