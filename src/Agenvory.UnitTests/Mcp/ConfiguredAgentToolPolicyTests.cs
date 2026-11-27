using Agenvory.Application.Interfaces;
using Agenvory.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Mcp;

/// <summary>
/// How a configured MCP grant reaches an agent whose tools are declared in code.
/// </summary>
public class ConfiguredAgentToolPolicyTests
{
    private static readonly IReadOnlyList<string> DeveloperTools =
        [ToolNames.FileRead, ToolNames.FileWrite];

    private static async Task<ConfiguredAgentToolPolicy> CreatePolicyAsync(
        bool enabled = true,
        params string[] grantTo)
    {
        var options = new McpOptions
        {
            Enabled = enabled,
            Servers =
            [
                new McpServerOptions
                {
                    Name = "files",
                    Command = "node",
                    GrantTo = grantTo.ToList(),
                },
            ],
        };

        var catalog = new McpToolCatalog(
            Options.Create(options),
            NullLoggerFactory.Instance,
            NullLogger<McpToolCatalog>.Instance,
            (_, _) => Task.FromResult<IMcpSession>(new FakeMcpSession()));

        await catalog.InitializeAsync(default);

        return new ConfiguredAgentToolPolicy(Options.Create(options), catalog);
    }

    [Fact]
    public async Task Resolve_AddsTheGrantedServersToolsToWhatTheAgentDeclares()
    {
        var policy = await CreatePolicyAsync(grantTo: "developer");

        var effective = policy.Resolve("developer", DeveloperTools);

        Assert.Contains(ToolNames.FileRead, effective);
        Assert.Contains("mcp__files__read_file", effective);
    }

    [Fact]
    public async Task Resolve_GrantsNothingToAnAgentThatWasNotNamed()
    {
        var policy = await CreatePolicyAsync(grantTo: "developer");

        // A newly connected server is visible in the catalogue but unreachable until
        // someone names an agent.
        Assert.Equal(DeveloperTools, policy.Resolve("writer", DeveloperTools));
    }

    [Fact]
    public async Task Resolve_GrantsNothingWhenNoAgentIsNamedAtAll()
    {
        var policy = await CreatePolicyAsync();

        Assert.Equal(DeveloperTools, policy.Resolve("developer", DeveloperTools));
    }

    [Fact]
    public async Task Resolve_GrantsNothingWhenMcpIsDisabled()
    {
        var policy = await CreatePolicyAsync(enabled: false, grantTo: "developer");

        Assert.Equal(DeveloperTools, policy.Resolve("developer", DeveloperTools));
    }

    [Fact]
    public async Task Resolve_MatchesTheAgentNameWithoutRegardToCasing()
    {
        var policy = await CreatePolicyAsync(grantTo: "Developer");

        Assert.Contains("mcp__files__read_file", policy.Resolve("developer", DeveloperTools));
    }

    [Fact]
    public async Task Resolve_LeavesTheDeclaredToolsIntact()
    {
        var policy = await CreatePolicyAsync(grantTo: "developer");

        var effective = policy.Resolve("developer", DeveloperTools);

        // A grant adds; it never replaces what an agent already had.
        Assert.All(DeveloperTools, tool => Assert.Contains(tool, effective));
    }

    [Fact]
    public async Task Resolve_GrantsNothingWhenTheServerFailedToConnect()
    {
        var options = new McpOptions
        {
            Enabled = true,
            Servers =
            [
                new McpServerOptions
                {
                    Name = "files",
                    Command = "node",
                    GrantTo = ["developer"],
                },
            ],
        };

        var catalog = new McpToolCatalog(
            Options.Create(options),
            NullLoggerFactory.Instance,
            NullLogger<McpToolCatalog>.Instance,
            (_, _) => throw new InvalidOperationException("not installed"));

        await catalog.InitializeAsync(default);

        var policy = new ConfiguredAgentToolPolicy(Options.Create(options), catalog);

        // Grants resolve against the live catalogue, not against configuration — an
        // agent is never offered a tool that would fail on every call.
        Assert.Equal(DeveloperTools, policy.Resolve("developer", DeveloperTools));
    }

    [Fact]
    public void DeclaredToolsOnlyPolicy_IsTheIdentity()
    {
        var policy = new Agenvory.Application.Tools.DeclaredToolsOnlyPolicy();

        Assert.Same(DeveloperTools, policy.Resolve("developer", DeveloperTools));
    }
}
