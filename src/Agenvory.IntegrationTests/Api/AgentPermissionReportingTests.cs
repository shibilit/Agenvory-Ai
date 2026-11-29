using System.Net.Http.Json;
using System.Text.Json;
using Agenvory.Application.Tools;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agenvory.IntegrationTests.Api;

/// <summary>
/// The agents endpoint must report the permissions an agent actually has.
/// </summary>
/// <remarks>
/// Regression. The endpoint originally reported <c>AgentDefinition.AllowedTools</c>, the
/// list declared in code, while the agent's real permission set at run time is that list
/// plus whatever configuration grants it. With an MCP server connected, an agent holding
/// sixteen filesystem tools — including write, move and copy — appeared to hold two. This
/// is the endpoint someone would audit permissions with, so under-reporting here is worse
/// than a cosmetic bug.
/// </remarks>
public class AgentPermissionReportingTests
    : IClassFixture<AgentPermissionReportingTests.GrantingFactory>
{
    private const string GrantedTool = "mcp__files__read_text_file";

    private readonly GrantingFactory _factory;

    public AgentPermissionReportingTests(GrantingFactory factory) => _factory = factory;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Grants one extra tool to the developer agent, as MCP configuration would.
    /// </summary>
    /// <remarks>
    /// Extends the shared factory rather than <c>WebApplicationFactory</c> directly, so
    /// it inherits the signing key, the seeded account and the authenticated client. A
    /// second factory configuring authentication for itself would be one more place to
    /// forget when the settings change.
    /// </remarks>
    public sealed class GrantingFactory : AgenvoryApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAgentToolPolicy>();
                services.AddSingleton<IAgentToolPolicy>(new GrantToDeveloperPolicy());
            });
        }

        private sealed class GrantToDeveloperPolicy : IAgentToolPolicy
        {
            public IReadOnlyList<string> Resolve(
                string agentName,
                IReadOnlyList<string> declaredTools) =>
                string.Equals(agentName, "developer", StringComparison.OrdinalIgnoreCase)
                    ? [.. declaredTools, GrantedTool]
                    : declaredTools;
        }
    }

    [Fact]
    public async Task GetAgent_ReportsAGrantedToolAlongsideTheDeclaredOnes()
    {
        var client = _factory.CreateClient();

        var agent = await client.GetFromJsonAsync<JsonElement>("/api/v1/agents/developer", Json);
        var tools = agent.GetProperty("allowedTools").EnumerateArray()
            .Select(tool => tool.GetString()!)
            .ToList();

        Assert.Contains("file_read", tools);
        Assert.Contains(GrantedTool, tools);
    }

    [Fact]
    public async Task ListAgents_ReportsGrantsToo()
    {
        var client = _factory.CreateClient();

        var agents = await client.GetFromJsonAsync<JsonElement>("/api/v1/agents", Json);
        var developer = agents.EnumerateArray()
            .Single(agent => agent.GetProperty("name").GetString() == "developer");

        Assert.Contains(
            GrantedTool,
            developer.GetProperty("allowedTools").EnumerateArray().Select(t => t.GetString()!));
    }

    [Fact]
    public async Task AnAgentWithNoGrant_ReportsOnlyWhatItDeclares()
    {
        var client = _factory.CreateClient();

        var agents = await client.GetFromJsonAsync<JsonElement>("/api/v1/agents", Json);

        foreach (var agent in agents.EnumerateArray())
        {
            if (agent.GetProperty("name").GetString() == "developer")
            {
                continue;
            }

            Assert.DoesNotContain(
                GrantedTool,
                agent.GetProperty("allowedTools").EnumerateArray().Select(t => t.GetString()!));
        }
    }
}
