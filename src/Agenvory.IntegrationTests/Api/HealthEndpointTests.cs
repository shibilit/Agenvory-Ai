using System.Net;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// Boots the real API host in-process and verifies the foundation endpoints.
/// </summary>
public class HealthEndpointTests : IClassFixture<AgenvoryApiFactory>
{
    private readonly AgenvoryApiFactory _factory;

    public HealthEndpointTests(AgenvoryApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Health_ReturnsHealthy()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ping_ReturnsServiceName()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/ping");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Agenvory.API", body);
    }
}
