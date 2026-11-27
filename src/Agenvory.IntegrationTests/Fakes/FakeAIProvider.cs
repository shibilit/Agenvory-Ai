using Agenvory.Application.Interfaces;

namespace Agenvory.IntegrationTests.Fakes;

/// <summary>
/// A deterministic stand-in for <see cref="IAIProvider"/>. Tests must never call the
/// real API: that would cost money, need a key in CI, and make results depend on a
/// remote service.
/// </summary>
public sealed class FakeAIProvider : IAIProvider
{
    /// <summary>The request the system under test actually sent.</summary>
    public AIRequest? LastRequest { get; private set; }

    public int CallCount { get; private set; }

    /// <summary>Replaces the canned reply for one test.</summary>
    public Func<AIRequest, AIResponse>? RespondWith { get; set; }

    /// <summary>When set, the provider throws instead of replying.</summary>
    public Exception? ThrowOnCall { get; set; }

    /// <summary>
    /// Simulates a slow model, so a run can be observed while it is still going.
    /// </summary>
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// Runs before the reply is produced. Lets a test act while a run is in flight —
    /// requesting cancellation, for instance.
    /// </summary>
    public Action<AIRequest>? BeforeCall { get; set; }

    public async Task<AIResponse> GenerateAsync(
        AIRequest request,
        CancellationToken cancellationToken)
    {
        LastRequest = request;
        CallCount++;

        BeforeCall?.Invoke(request);

        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (ThrowOnCall is not null)
        {
            throw ThrowOnCall;
        }

        var response = RespondWith?.Invoke(request) ?? new AIResponse(
            Content: "Paris is the capital of France.",
            InputTokens: 12,
            OutputTokens: 8,
            Model: request.Model ?? "claude-opus-5-5",
            StopReason: "end_turn");

        return response;
    }

    public void Reset()
    {
        LastRequest = null;
        CallCount = 0;
        RespondWith = null;
        ThrowOnCall = null;
        Delay = TimeSpan.Zero;
        BeforeCall = null;
    }
}
