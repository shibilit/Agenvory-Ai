using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Interfaces;

namespace Agenvory.IntegrationTests.Api;

public class UsageEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public UsageEndpointTests(AgenvoryApiFactory factory)
    {
        _factory = factory;
        _factory.ResetDoubles();
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetUsage_ReturnsTotalsBrokenDownByModel()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/usage");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, body.GetProperty("calls").GetInt32());
        Assert.Equal(1, body.GetProperty("failedCalls").GetInt32());
        Assert.Equal(450, body.GetProperty("totalTokens").GetInt32());
        Assert.Equal(0.0066m, body.GetProperty("estimatedCostUsd").GetDecimal());

        var byModel = body.GetProperty("byModel").EnumerateArray().ToList();
        Assert.Equal(2, byModel.Count);
        Assert.Equal("claude-opus-5-5", byModel[0].GetProperty("model").GetString());
    }

    [Fact]
    public async Task GetUsage_DefaultsToTheLastThirtyDays()
    {
        var client = _factory.CreateClient();

        await client.GetAsync("/api/v1/usage");

        var from = _factory.UsageReports.RequestedFrom!.Value;
        var to = _factory.UsageReports.RequestedTo!.Value;

        Assert.Equal(30, (to - from).Days);
    }

    [Fact]
    public async Task GetUsage_HonoursAnExplicitWindow()
    {
        var client = _factory.CreateClient();

        var from = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero);

        // Escaped, because the "+00:00" offset in a round-trip timestamp would
        // otherwise be read as a space in a query string and fail to parse.
        await client.GetAsync(
            $"/api/v1/usage?from={Uri.EscapeDataString(from.ToString("O"))}" +
            $"&to={Uri.EscapeDataString(to.ToString("O"))}");

        Assert.Equal(from, _factory.UsageReports.RequestedFrom);
        Assert.Equal(to, _factory.UsageReports.RequestedTo);
    }

    [Fact]
    public async Task GetUsage_RejectsAnInvertedWindow()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync(
            "/api/v1/usage?from=2026-11-08T00:00:00Z&to=2026-11-01T00:00:00Z");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GetUsage_ReportsNullCost_WhenAModelCannotBePriced()
    {
        _factory.UsageReports.Summary = new UsageSummary(
            From: DateTimeOffset.UtcNow.AddDays(-1),
            To: DateTimeOffset.UtcNow,
            Calls: 2,
            FailedCalls: 0,
            InputTokens: 100,
            OutputTokens: 100,
            EstimatedCostUsd: null,
            ByModel: [new ModelUsage("some-future-model", 2, 100, 100, null)]);

        var client = _factory.CreateClient();

        var body = await client.GetFromJsonAsync<JsonElement>("/api/v1/usage", Json);

        // Null travels all the way to the client rather than being coerced to 0.
        Assert.Equal(JsonValueKind.Null, body.GetProperty("estimatedCostUsd").ValueKind);
        Assert.Equal(
            JsonValueKind.Null,
            body.GetProperty("byModel")[0].GetProperty("estimatedCostUsd").ValueKind);
    }
}
