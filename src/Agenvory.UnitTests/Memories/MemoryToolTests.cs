using System.Text.Json;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Application.Tools;
using Agenvory.Domain.Enums;
using Agenvory.Infrastructure.Memories;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Memories;

/// <summary>
/// The two memory tools, against a recording stand-in for the store.
/// </summary>
public class MemoryToolTests
{
    /// <summary>
    /// Records what the tools asked of the store, so the tests can assert on the call
    /// rather than on a database.
    /// </summary>
    private sealed class RecordingMemoryService : IMemoryService
    {
        public NewMemory? LastWrite { get; private set; }

        public MemoryQuery? LastQuery { get; private set; }

        public List<MemoryMatch> Matches { get; } = [];

        public Exception? ThrowOnWrite { get; set; }

        public Task<StoredMemory> RememberAsync(
            NewMemory memory, CancellationToken cancellationToken)
        {
            if (ThrowOnWrite is not null)
            {
                throw ThrowOnWrite;
            }

            LastWrite = memory;

            return Task.FromResult(new StoredMemory(
                Guid.NewGuid(), memory.Content, memory.Category, memory.Metadata,
                memory.Source, memory.CreatedByRunId, memory.ExpiresAt,
                DateTimeOffset.UtcNow));
        }

        public Task<IReadOnlyList<MemoryMatch>> RecallAsync(
            MemoryQuery query, CancellationToken cancellationToken)
        {
            LastQuery = query;
            return Task.FromResult<IReadOnlyList<MemoryMatch>>(Matches);
        }

        public Task<IReadOnlyList<StoredMemory>> ListAsync(
            string? category, int limit, bool includeExpired,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredMemory>>([]);

        public Task<StoredMemory?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<StoredMemory?>(null);

        public Task<bool> ForgetAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private readonly RecordingMemoryService _store = new();

    private static IOptions<MemoryOptions> Options(bool allowAgentWrites = false) =>
        Microsoft.Extensions.Options.Options.Create(
            new MemoryOptions { AllowAgentWrites = allowAgentWrites });

    // ---- memory_search -----------------------------------------------------------

    [Fact]
    public async Task Search_PassesTheQueryCategoryAndLimitThrough()
    {
        var tool = new MemorySearchTool(_store);

        await tool.ExecuteAsync(
            new ToolInput("""{"query":"supplier terms","category":"pricing","limit":3}"""),
            default);

        Assert.Equal("supplier terms", _store.LastQuery!.Text);
        Assert.Equal("pricing", _store.LastQuery.Category);
        Assert.Equal(3, _store.LastQuery.Limit);
    }

    [Fact]
    public async Task Search_ReportsEachMatchWithItsSourceAndRank()
    {
        _store.Matches.Add(new MemoryMatch(
            new StoredMemory(
                Guid.NewGuid(), "Acme leads the market.", "competitors", null,
                MemorySource.Agent, null, null, DateTimeOffset.UtcNow),
            Rank: 0.42d));

        var tool = new MemorySearchTool(_store);
        var output = await tool.ExecuteAsync(
            new ToolInput("""{"query":"acme"}"""), default);

        Assert.False(output.IsError);

        using var document = JsonDocument.Parse(output.Json);
        var match = document.RootElement.GetProperty("matches")[0];

        Assert.Equal(1, document.RootElement.GetProperty("count").GetInt32());
        Assert.Equal("Acme leads the market.", match.GetProperty("content").GetString());
        // Provenance travels with the result. A tool result that said only "Acme leads
        // the market" would hand the model an agent's guess as a bare assertion.
        Assert.Equal("Agent", match.GetProperty("source").GetString());
        Assert.Equal(0.42d, match.GetProperty("rank").GetDouble(), 6);
    }

    [Fact]
    public async Task Search_WithNoMatches_IsAnEmptyResultNotAnError()
    {
        var tool = new MemorySearchTool(_store);
        var output = await tool.ExecuteAsync(
            new ToolInput("""{"query":"nothing stored about this"}"""), default);

        // An error would tell the model the tool is broken and invite a retry. Nothing
        // stored is a real answer.
        Assert.False(output.IsError);
        using var document = JsonDocument.Parse(output.Json);
        Assert.Equal(0, document.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Search_RejectsABlankQuery()
    {
        var tool = new MemorySearchTool(_store);
        var output = await tool.ExecuteAsync(new ToolInput("""{"query":"  "}"""), default);

        Assert.True(output.IsError);
        Assert.Null(_store.LastQuery);
    }

    [Fact]
    public void Search_NeedsNoApproval()
    {
        // It reads. Gating a read behind approval would mean the approval queue filled
        // with calls nobody needs to see.
        Assert.False(new MemorySearchTool(_store).RequiresApproval);
    }

    // ---- memory_write ------------------------------------------------------------

    [Fact]
    public async Task Write_IsRefusedWhenAgentWritesAreDisabled()
    {
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: false));

        var output = await tool.ExecuteAsync(
            new ToolInput("""{"content":"The margin is 22%."}"""), default);

        Assert.True(output.IsError);
        Assert.Contains("disabled", output.FailureReason, StringComparison.OrdinalIgnoreCase);
        // Refused before the store is touched, not after.
        Assert.Null(_store.LastWrite);
    }

    [Fact]
    public async Task Write_IsRefusedByDefault()
    {
        // The default matters more than the switch: a deployment that never sets
        // Memory:AllowAgentWrites must not have agents writing to memory.
        var tool = new MemoryWriteTool(
            _store, Microsoft.Extensions.Options.Options.Create(new MemoryOptions()));

        var output = await tool.ExecuteAsync(
            new ToolInput("""{"content":"Something."}"""), default);

        Assert.True(output.IsError);
    }

    [Fact]
    public async Task Write_AttributesTheMemoryToTheAgentAndTheRun()
    {
        var runId = Guid.NewGuid();
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: true));

        var output = await tool.ExecuteAsync(
            new ToolInput(
                """{"content":"Contract renews each January.","category":"contracts"}""",
                RunId: runId,
                AgentName: "analyst"),
            default);

        Assert.False(output.IsError);
        Assert.Equal("Contract renews each January.", _store.LastWrite!.Content);
        Assert.Equal("contracts", _store.LastWrite.Category);
        Assert.Equal(MemorySource.Agent, _store.LastWrite.Source);
        Assert.Equal(runId, _store.LastWrite.CreatedByRunId);
    }

    [Fact]
    public async Task Write_IgnoresASourceSuppliedInTheInput()
    {
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: true));

        // The schema forbids extra properties, so ToolExecutor would reject this before
        // the tool ran. Asserted here as well because the guarantee that matters is the
        // tool's own: provenance a writer can choose is not provenance.
        await tool.ExecuteAsync(
            new ToolInput("""{"content":"A fact.","source":"Operator"}"""), default);

        Assert.Equal(MemorySource.Agent, _store.LastWrite!.Source);
    }

    [Fact]
    public async Task Write_TurnsExpiresInDaysIntoAnExpiryDate()
    {
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: true));

        await tool.ExecuteAsync(
            new ToolInput("""{"content":"Promotion runs this quarter.","expiresInDays":30}"""),
            default);

        var expiresAt = _store.LastWrite!.ExpiresAt;
        Assert.NotNull(expiresAt);
        Assert.InRange(
            expiresAt.Value,
            DateTimeOffset.UtcNow.AddDays(29),
            DateTimeOffset.UtcNow.AddDays(31));
    }

    [Fact]
    public async Task Write_WithoutAnExpiry_StoresNone()
    {
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: true));

        await tool.ExecuteAsync(
            new ToolInput("""{"content":"Head office is in Kochi."}"""), default);

        Assert.Null(_store.LastWrite!.ExpiresAt);
    }

    [Fact]
    public async Task Write_ReportsAStoreRejectionAsAReadableError()
    {
        _store.ThrowOnWrite = new ArgumentException("A memory may be at most 10 characters.");
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: true));

        var output = await tool.ExecuteAsync(
            new ToolInput("""{"content":"Far too long for the store."}"""), default);

        // An exception here would become a failed tool call with no explanation. The
        // message is what lets the model shorten the content and try again.
        Assert.True(output.IsError);
        Assert.Contains("at most 10 characters", output.FailureReason);
    }

    [Fact]
    public async Task Write_RejectsBlankContent()
    {
        var tool = new MemoryWriteTool(_store, Options(allowAgentWrites: true));

        var output = await tool.ExecuteAsync(new ToolInput("""{"content":"   "}"""), default);

        Assert.True(output.IsError);
        Assert.Null(_store.LastWrite);
    }

    // ---- both --------------------------------------------------------------------

    [Theory]
    [InlineData(ToolNames.MemorySearch)]
    [InlineData(ToolNames.MemoryWrite)]
    public void BothTools_UseTheirToolNamesConstant(string name)
    {
        ITool[] tools =
        [
            new MemorySearchTool(_store),
            new MemoryWriteTool(_store, Options()),
        ];

        Assert.Contains(name, tools.Select(t => t.Name));
    }

    [Fact]
    public void BothSchemas_ForbidUnknownProperties()
    {
        ITool[] tools =
        [
            new MemorySearchTool(_store),
            new MemoryWriteTool(_store, Options()),
        ];

        foreach (var tool in tools)
        {
            using var schema = JsonDocument.Parse(tool.InputSchema);
            Assert.False(
                schema.RootElement.GetProperty("additionalProperties").GetBoolean(),
                tool.Name);
        }
    }
}
