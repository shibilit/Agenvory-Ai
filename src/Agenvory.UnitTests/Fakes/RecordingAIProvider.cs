using Agenvory.Application.Interfaces;

namespace Agenvory.UnitTests.Fakes;

/// <summary>
/// Captures exactly what an agent sent to the model, so prompt assembly and limit
/// plumbing can be asserted without a network call.
/// </summary>
public sealed class RecordingAIProvider : IAIProvider
{
    public AIRequest? LastRequest { get; private set; }

    public int CallCount { get; private set; }

    public Func<AIRequest, AIResponse>? RespondWith { get; set; }

    public Exception? ThrowOnCall { get; set; }

    /// <summary>Simulates a slow model so an agent's own deadline can be exercised.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public async Task<AIResponse> GenerateAsync(AIRequest request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        CallCount++;

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (ThrowOnCall is not null)
        {
            throw ThrowOnCall;
        }

        return RespondWith?.Invoke(request) ?? new AIResponse(
            Content: "ok",
            InputTokens: 10,
            OutputTokens: 5,
            Model: request.Model ?? "claude-opus-5-5",
            StopReason: "end_turn");
    }
}
