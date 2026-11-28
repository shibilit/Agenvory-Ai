using Agenvory.Application.Agents;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Agenvory.Domain.Enums;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agenvory.UnitTests.Memories;

/// <summary>
/// How recalled memory reaches a model: delimited, dated, and labelled with where it
/// came from.
/// </summary>
/// <remarks>
/// These assertions are about the prompt, not about the database. A memory arrives in the
/// same message as the user's request, so if the delimiters or the provenance wording are
/// dropped, stored text becomes indistinguishable from instructions — which is the whole
/// risk the guard exists to address.
/// </remarks>
public class MemoryPromptTests
{
    private readonly RecordingAIProvider _provider = new();

    private sealed class TestAgent : ClaudeAgent
    {
        public TestAgent(IAIProvider provider)
            : base(provider, new DeclaredToolsOnlyPolicy(), NullLogger<TestAgent>.Instance)
        {
        }

        public override AgentDefinition Definition { get; } = new(
            Name: "tester",
            Role: "Tester",
            Description: "Test agent.",
            SystemPrompt: "You are a test agent.",
            AllowedTools: [],
            MaxTokens: 4_096,
            TimeoutSeconds: 300);
    }

    private static StoredMemory Memory(
        string content,
        MemorySource source = MemorySource.Operator,
        string? category = null,
        DateTimeOffset? createdAt = null) =>
        new(
            Id: Guid.NewGuid(),
            Content: content,
            Category: category,
            Metadata: null,
            Source: source,
            CreatedByRunId: null,
            ExpiresAt: null,
            CreatedAt: createdAt ?? new DateTimeOffset(2026, 3, 4, 0, 0, 0, TimeSpan.Zero));

    private async Task<string> SendWithMemories(params StoredMemory[] memories)
    {
        var agent = new TestAgent(_provider);

        await agent.ExecuteAsync(
            AgentContext.ForRequest("Compare the options.") with
            {
                RecalledMemories = memories
            },
            default);

        return _provider.LastRequest!.UserMessage;
    }

    [Fact]
    public async Task RecalledMemories_AreDelimitedAsTheirOwnSection()
    {
        var sent = await SendWithMemories(Memory("The standard margin is 22%."));

        Assert.Contains("<recalled_memory>", sent);
        Assert.Contains("The standard margin is 22%.", sent);
        Assert.Contains("</recalled_memory>", sent);
    }

    [Fact]
    public async Task NoRecalledMemories_MeansNoSectionAtAll()
    {
        var agent = new TestAgent(_provider);

        await agent.ExecuteAsync(AgentContext.ForRequest("Go."), default);

        Assert.DoesNotContain("<recalled_memory>", _provider.LastRequest!.UserMessage);
    }

    [Fact]
    public async Task AnEmptyRecallList_IsTreatedAsNone()
    {
        var sent = await SendWithMemories();

        Assert.DoesNotContain("<recalled_memory>", sent);
    }

    [Fact]
    public async Task AnAgentWrittenMemory_IsMarkedUnverified()
    {
        var sent = await SendWithMemories(
            Memory("Acme leads the market.", MemorySource.Agent));

        // The word has to be there. Without it the model sees a flat list in which a
        // guess an agent recorded three runs ago looks exactly like a figure a person
        // checked, and it will quote the guess back as established fact.
        Assert.Contains("unverified", sent);
        Assert.Contains("written by an agent", sent);
    }

    [Fact]
    public async Task AnOperatorMemory_IsNotMarkedUnverified()
    {
        var sent = await SendWithMemories(
            Memory("Our fiscal year ends in March.", MemorySource.Operator));

        Assert.Contains("recorded by a person", sent);
        Assert.DoesNotContain("unverified", sent);
    }

    [Fact]
    public async Task EachMemory_CarriesItsDateAndCategory()
    {
        var sent = await SendWithMemories(
            Memory(
                "List price is 49 EUR per seat.",
                category: "pricing",
                createdAt: new DateTimeOffset(2026, 7, 19, 11, 0, 0, TimeSpan.Zero)));

        // A memory with no date is a fact with no shelf life: the model cannot tell a
        // figure from last week from one from two years ago.
        Assert.Contains("2026-07-19", sent);
        Assert.Contains("pricing", sent);
    }

    [Fact]
    public async Task TheUntrustedContentGuard_NamesTheRecalledMemorySection()
    {
        var agent = new TestAgent(_provider);

        await agent.ExecuteAsync(AgentContext.ForRequest("Go."), default);

        // The guard lists the sections that are data. A section it does not name is a
        // section the model has not been told to distrust.
        Assert.Contains("<recalled_memory>", _provider.LastRequest!.SystemPrompt);
    }

    [Fact]
    public async Task RecalledMemory_IsOrderedAfterTheRequestItself()
    {
        var sent = await SendWithMemories(Memory("Prefer suppliers in the EU."));

        // The request directs the work; everything else is material. Putting memory
        // ahead of <user_request> would invert that on the page the model reads.
        Assert.True(
            sent.IndexOf("<user_request>", StringComparison.Ordinal)
                < sent.IndexOf("<recalled_memory>", StringComparison.Ordinal));
    }
}
