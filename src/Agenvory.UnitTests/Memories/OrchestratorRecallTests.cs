using Agenvory.Application.Agents;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Enums;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Memories;

/// <summary>
/// How a run uses memory: recalled once, given to every agent, and never able to stop a
/// run from happening.
/// </summary>
public class OrchestratorRecallTests
{
    private sealed class ScriptedMemoryService : IMemoryService
    {
        public int RecallCalls { get; private set; }

        public List<MemoryQuery> Queries { get; } = [];

        public List<MemoryMatch> Matches { get; } = [];

        public Exception? ThrowOnRecall { get; set; }

        public Task<IReadOnlyList<MemoryMatch>> RecallAsync(
            MemoryQuery query, CancellationToken cancellationToken)
        {
            RecallCalls++;
            Queries.Add(query);

            if (ThrowOnRecall is not null)
            {
                throw ThrowOnRecall;
            }

            return Task.FromResult<IReadOnlyList<MemoryMatch>>(Matches);
        }

        public Task<StoredMemory> RememberAsync(
            NewMemory memory, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StoredMemory>> ListAsync(
            string? category, int limit, bool includeExpired,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredMemory>>([]);

        public Task<StoredMemory?> FindAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<StoredMemory?>(null);

        public Task<bool> ForgetAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private readonly Dictionary<string, StubAgent> _agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ScriptedMemoryService _memory = new();

    private StubAgent Agent(string name) =>
        _agents.TryGetValue(name, out var existing)
            ? existing
            : _agents[name] = new StubAgent(name);

    private AgentOrchestrator Build(IMemoryService? memory)
    {
        foreach (var name in AgentNames.All)
        {
            Agent(name);
        }

        var registry = new AgentRegistry(_agents.Values.Cast<IAgent>().ToList());
        var options = Options.Create(new OrchestratorOptions());

        return new AgentOrchestrator(
            registry,
            new TaskPlanValidator(registry, options),
            options,
            NullLogger<AgentOrchestrator>.Instance,
            memory);
    }

    private const string PlanJson = """
        {
          "goal": "Compare gym software",
          "tasks": [
            { "id": "t1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
            { "id": "t2", "agent": "writer", "description": "Write it up", "dependsOn": ["t1"] }
          ]
        }
        """;

    private void PlannerReturnsAPlan() =>
        Agent(AgentNames.Planner).Always(_ =>
            Agent(AgentNames.Planner).Success(PlanJson));

    private void AddMemory(string content, MemorySource source = MemorySource.Operator) =>
        _memory.Matches.Add(new MemoryMatch(
            new StoredMemory(
                Guid.NewGuid(), content, null, null, source, null, null,
                DateTimeOffset.UtcNow),
            Rank: 0.5d));

    [Fact]
    public async Task ARunWithNoMemoryService_BehavesExactlyAsBefore()
    {
        PlannerReturnsAPlan();

        var result = await Build(memory: null).RunAsync("Compare gym software", null, default);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.All(
            _agents.Values.SelectMany(a => a.Calls),
            context => Assert.Null(context.RecalledMemories));
    }

    [Fact]
    public async Task RecallHappensOncePerRun_NotOncePerTask()
    {
        PlannerReturnsAPlan();
        AddMemory("The budget ceiling is 50k.");

        await Build(_memory).RunAsync("Compare gym software", null, default);

        // Three agent calls happen in this run — planner, researcher, writer — and one
        // recall. Recalling per task would multiply the queries and hand each step a
        // different view of what the organization knows.
        Assert.Equal(1, _memory.RecallCalls);
    }

    [Fact]
    public async Task TheRecallQuery_IsTheUsersRequest()
    {
        PlannerReturnsAPlan();

        await Build(_memory).RunAsync("Compare gym software for Kochi", null, default);

        Assert.Equal("Compare gym software for Kochi", _memory.Queries.Single().Text);
    }

    [Fact]
    public async Task RecalledMemories_ReachThePlannerAndEveryTask()
    {
        PlannerReturnsAPlan();
        AddMemory("We already shortlisted four vendors in March.");

        await Build(_memory).RunAsync("Compare gym software", null, default);

        foreach (var agent in new[]
                 { AgentNames.Planner, AgentNames.Researcher, AgentNames.Writer })
        {
            var context = Assert.Single(Agent(agent).Calls);
            var recalled = Assert.Single(context.RecalledMemories!);
            Assert.Equal("We already shortlisted four vendors in March.", recalled.Content);
        }
    }

    [Fact]
    public async Task NothingRecalled_IsPassedAsNoneRatherThanAnEmptySection()
    {
        PlannerReturnsAPlan();

        await Build(_memory).RunAsync("Compare gym software", null, default);

        Assert.All(
            _agents.Values.SelectMany(a => a.Calls),
            context => Assert.Null(context.RecalledMemories));
    }

    [Fact]
    public async Task AFailedRecall_DoesNotFailTheRun()
    {
        PlannerReturnsAPlan();
        _memory.ThrowOnRecall = new InvalidOperationException("the database is unreachable");

        var result = await Build(_memory).RunAsync("Compare gym software", null, default);

        // Recall makes a run better informed; it is not an input the run cannot proceed
        // without. Failing a request the model could have answered because a search
        // query errored would be the wrong trade.
        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.All(
            _agents.Values.SelectMany(a => a.Calls),
            context => Assert.Null(context.RecalledMemories));
    }

    [Fact]
    public async Task PlanAsync_OnItsOwn_DoesNotTouchMemory()
    {
        PlannerReturnsAPlan();

        await Build(_memory).PlanAsync("Compare gym software", null, default);

        // The plan-preview endpoint is one model call and no database read. A preview
        // that quietly queried memory would make "see the plan without paying for the
        // run" less true than it says.
        Assert.Equal(0, _memory.RecallCalls);
    }
}
