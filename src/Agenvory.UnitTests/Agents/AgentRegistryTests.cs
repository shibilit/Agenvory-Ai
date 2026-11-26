using Agenvory.Application.Agents;
using Agenvory.Application.Exceptions;
using Agenvory.Application.Interfaces;

namespace Agenvory.UnitTests.Agents;

public class AgentRegistryTests
{
    private sealed class StubAgent : IAgent
    {
        public StubAgent(string name) => Definition = new AgentDefinition(
            Name: name,
            Role: "Stub",
            Description: "Stub agent.",
            SystemPrompt: $"Prompt for {name}.",
            AllowedTools: []);

        public AgentDefinition Definition { get; }

        public string Name => Definition.Name;

        public string Role => Definition.Role;

        public Task<AgentResult> ExecuteAsync(AgentContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentResult(Name, "stub", true));
    }

    [Fact]
    public void Get_ResolvesByExactName()
    {
        var registry = new AgentRegistry([new StubAgent("researcher")]);

        Assert.Equal("researcher", registry.Get("researcher").Name);
    }

    [Theory]
    [InlineData("RESEARCHER")]
    [InlineData("Researcher")]
    [InlineData("  researcher  ")]
    public void Get_IgnoresCasingAndSurroundingWhitespace(string requested)
    {
        // Names arrive from route values and from model-generated task plans, so neither
        // casing nor stray whitespace should decide whether a run proceeds.
        var registry = new AgentRegistry([new StubAgent("researcher")]);

        Assert.Equal("researcher", registry.Get(requested).Name);
    }

    [Fact]
    public void Get_ThrowsWithTheKnownNames_WhenTheAgentIsUnknown()
    {
        var registry = new AgentRegistry([new StubAgent("researcher"), new StubAgent("writer")]);

        var exception = Assert.Throws<AgentNotFoundException>(() => registry.Get("archivist"));

        Assert.Equal("archivist", exception.RequestedName);
        Assert.Contains("researcher", exception.Message);
        Assert.Contains("writer", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void TryGet_IsFalseForAMissingName(string? name)
    {
        var registry = new AgentRegistry([new StubAgent("researcher")]);

        Assert.False(registry.TryGet(name!, out var agent));
        Assert.Null(agent);
    }

    [Fact]
    public void Contains_ReportsMembership()
    {
        var registry = new AgentRegistry([new StubAgent("researcher")]);

        Assert.True(registry.Contains("researcher"));
        Assert.False(registry.Contains("analyst"));
    }

    [Fact]
    public void Construction_FailsOnDuplicateNames()
    {
        // Otherwise which agent ran would depend on DI registration order.
        var exception = Assert.Throws<InvalidOperationException>(
            () => new AgentRegistry([new StubAgent("writer"), new StubAgent("WRITER")]));

        Assert.Contains("unique", exception.Message);
    }

    [Fact]
    public void Definitions_SortKnownAgentsIntoPipelineOrder_AndUnknownOnesLast()
    {
        var registry = new AgentRegistry([
            new StubAgent("custom-agent"),
            new StubAgent(AgentNames.Reviewer),
            new StubAgent(AgentNames.Planner),
        ]);

        Assert.Equal(
            [AgentNames.Planner, AgentNames.Reviewer, "custom-agent"],
            registry.Definitions.Select(d => d.Name).ToList());
    }

    [Fact]
    public void AnEmptyRegistry_IsValidButResolvesNothing()
    {
        var registry = new AgentRegistry([]);

        Assert.Empty(registry.Definitions);
        Assert.Throws<AgentNotFoundException>(() => registry.Get("researcher"));
    }
}
