using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Exceptions;
using Agenvory.Application.Interfaces;

namespace Agenvory.IntegrationTests.Api;

public class CompletionEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public CompletionEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.Provider.Reset();
    }

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Complete_ReturnsContentAndTokenUsage()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new
        {
            message = "What is the capital of France?"
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal("Paris is the capital of France.", body.GetProperty("content").GetString());
        Assert.Equal("claude-opus-5-5", body.GetProperty("model").GetString());
        Assert.Equal(12, body.GetProperty("inputTokens").GetInt32());
        Assert.Equal(8, body.GetProperty("outputTokens").GetInt32());
        Assert.False(body.GetProperty("refused").GetBoolean());
        Assert.False(body.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Complete_EstimatesCostForAPricedModel()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new { message = "Hello" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        // 12 input + 8 output on claude-opus-5-5 = (12*4 + 8*20) / 1e6
        Assert.Equal(0.00020800m, body.GetProperty("estimatedCostUsd").GetDecimal());
    }

    [Fact]
    public async Task Complete_PassesTheSystemPromptThrough()
    {
        var client = _factory.CreateClient();

        await client.PostAsJsonAsync("/api/v1/ai/complete", new
        {
            message = "Summarize this.",
            systemPrompt = "You are a terse analyst."
        });

        Assert.NotNull(_factory.Provider.LastRequest);
        Assert.Equal("You are a terse analyst.", _factory.Provider.LastRequest!.SystemPrompt);
        Assert.Equal("Summarize this.", _factory.Provider.LastRequest.UserMessage);
    }

    [Fact]
    public async Task Complete_RejectsAnEmptyMessage()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new { message = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _factory.Provider.CallCount);
    }

    [Fact]
    public async Task Complete_SurfacesARefusalInsteadOfPassingEmptyContentOffAsAnAnswer()
    {
        _factory.Provider.RespondWith = _ => new AIResponse(
            Content: string.Empty,
            InputTokens: 20,
            OutputTokens: 0,
            Model: "claude-opus-5-5",
            StopReason: "refusal",
            IsRefusal: true);

        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new { message = "..." });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("refused").GetBoolean());
        Assert.Equal("refusal", body.GetProperty("stopReason").GetString());
    }

    [Fact]
    public async Task Complete_FlagsATruncatedReply()
    {
        _factory.Provider.RespondWith = _ => new AIResponse(
            Content: "A partial ans",
            InputTokens: 10,
            OutputTokens: 4,
            Model: "claude-opus-5-5",
            StopReason: "max_tokens");

        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new { message = "Write an essay." });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.True(body.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Complete_Returns502WithRetryableFlag_WhenTheProviderRateLimits()
    {
        _factory.Provider.ThrowOnCall = new AIProviderException(
            "Claude call failed: rate limited", isRetryable: true, statusCode: 429,
            errorType: "AnthropicRateLimitException");

        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new { message = "Hello" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.True(body.GetProperty("retryable").GetBoolean());
        Assert.Equal(429, body.GetProperty("providerStatusCode").GetInt32());
    }

    [Fact]
    public async Task Complete_Returns502WithoutRetryableFlag_WhenTheRequestItselfIsBad()
    {
        _factory.Provider.ThrowOnCall = new AIProviderException(
            "Claude call failed: unknown model", isRetryable: false, statusCode: 404,
            errorType: "AnthropicNotFoundException");

        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/ai/complete", new
        {
            message = "Hello",
            model = "claude-not-a-real-model"
        });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.False(body.GetProperty("retryable").GetBoolean());
    }
}
