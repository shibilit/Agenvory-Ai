using Agenvory.Application.Agents;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.Domain.Enums;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Orchestration;

/// <summary>
/// The revision loop is the one place a run could spin indefinitely: a Reviewer that
/// never approves asks for another round forever. These tests pin the bound.
/// </summary>
public class OrchestratorReviewLoopTests
{
    private readonly Dictionary<string, StubAgent> _agents = new(StringComparer.OrdinalIgnoreCase);
    private OrchestratorOptions _options = new();

    private StubAgent Agent(string name) =>
        _agents.TryGetValue(name, out var existing)
            ? existing
            : _agents[name] = new StubAgent(name);

    private AgentOrchestrator Build()
    {
        foreach (var name in AgentNames.All)
        {
            Agent(name);
        }

        var registry = new AgentRegistry(_agents.Values.Cast<IAgent>().ToList());
        var options = Options.Create(_options);

        return new AgentOrchestrator(
            registry,
            new TaskPlanValidator(registry, options),
            options,
            NullLogger<AgentOrchestrator>.Instance);
    }

    /// <summary>write -> review, the shape the Planner is told to produce.</summary>
    private const string WriteThenReview = """
        {
          "goal": "Produce a report",
          "tasks": [
            { "id": "t1", "agent": "writer", "description": "Write the report", "dependsOn": [] },
            { "id": "t2", "agent": "reviewer", "description": "Review the report", "dependsOn": ["t1"] }
          ]
        }
        """;

    private void PlannerReturnsWriteThenReview() =>
        Agent(AgentNames.Planner).ThenSucceeds(WriteThenReview);

    // ---------- verdict parsing ----------

    [Theory]
    [InlineData("VERDICT: APPROVED", true)]
    [InlineData("verdict: approved", true)]
    [InlineData("VERDICT:APPROVED", true)]
    [InlineData("  VERDICT: APPROVED  ", true)]
    [InlineData("VERDICT: APPROVED\n\nFindings: none", true)]
    [InlineData("VERDICT: REVISE", false)]
    [InlineData("VERDICT: REVISE\n\nFindings: the figures are wrong", false)]
    public void IsApproved_ReadsTheVerdictLine(string output, bool expected)
    {
        Assert.Equal(expected, ReviewVerdict.IsApproved(output));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("The report looks great to me!")]
    [InlineData("APPROVED")]
    [InlineData("VERDICT: looks fine")]
    [InlineData("I approve this report. VERDICT: REVISE")]
    public void IsApproved_TreatsAnythingItCannotReadAsNotApproved(string output)
    {
        // Waving work through on a formatting slip is the worse failure.
        Assert.False(ReviewVerdict.IsApproved(output));
    }

    [Fact]
    public void IsApproved_FindsTheVerdictOnALaterLine()
    {
        Assert.True(ReviewVerdict.IsApproved("Reviewing now.\nVERDICT: APPROVED\nDone."));
    }

    // ---------- the loop ----------

    [Fact]
    public async Task RunAsync_DoesNoRevisionRoundWhenTheReviewerApproves()
    {
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer).ThenSucceeds("# The report");
        Agent(AgentNames.Reviewer).ThenSucceeds("VERDICT: APPROVED\n\nFindings: none.");

        var result = await Build().RunAsync("Produce a report", null, default);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.True(result.ReviewApproved);
        Assert.Equal(0, result.ReviewIterations);
        Assert.Equal(1, Agent(AgentNames.Writer).CallCount);
        Assert.Equal(1, Agent(AgentNames.Reviewer).CallCount);
    }

    [Fact]
    public async Task RunAsync_RevisesOnceThenApproves()
    {
        _options = new OrchestratorOptions { MaxReviewIterations = 2 };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer)
            .ThenSucceeds("# Draft one")
            .ThenSucceeds("# Draft two, corrected");
        Agent(AgentNames.Reviewer)
            .ThenSucceeds("VERDICT: REVISE\n\nFindings: the pricing table is wrong.")
            .ThenSucceeds("VERDICT: APPROVED");

        var result = await Build().RunAsync("Produce a report", null, default);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.True(result.ReviewApproved);
        Assert.Equal(1, result.ReviewIterations);
        Assert.Equal(2, Agent(AgentNames.Writer).CallCount);
        Assert.Equal(2, Agent(AgentNames.Reviewer).CallCount);
        Assert.Equal("# Draft two, corrected", result.FinalOutput);
    }

    [Fact]
    public async Task RunAsync_HandsTheReviewersFindingsToTheTaskBeingRevised()
    {
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer).ThenSucceeds("# Draft one").ThenSucceeds("# Draft two");
        Agent(AgentNames.Reviewer)
            .ThenSucceeds("VERDICT: REVISE\n\nFindings: the pricing table is wrong.")
            .ThenSucceeds("VERDICT: APPROVED");

        await Build().RunAsync("Produce a report", null, default);

        var revision = Agent(AgentNames.Writer).Calls[1];

        Assert.Contains("### Reviewer feedback to address", revision.PreviousResults);
        Assert.Contains("the pricing table is wrong", revision.PreviousResults);
    }

    [Fact]
    public async Task RunAsync_ReRunsTheReviewerAgainstTheRevisedWork()
    {
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer).ThenSucceeds("# Draft one").ThenSucceeds("# Draft two");
        Agent(AgentNames.Reviewer)
            .ThenSucceeds("VERDICT: REVISE\n\nFindings: wrong.")
            .ThenSucceeds("VERDICT: APPROVED");

        await Build().RunAsync("Produce a report", null, default);

        var secondReview = Agent(AgentNames.Reviewer).Calls[1];

        Assert.Contains("# Draft two", secondReview.PreviousResults);
        Assert.DoesNotContain("# Draft one", secondReview.PreviousResults);
    }

    [Fact]
    public async Task RunAsync_StopsAtTheIterationLimitWhenTheReviewerNeverApproves()
    {
        _options = new OrchestratorOptions { MaxReviewIterations = 2 };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Reviewer).Always(_ =>
            Agent(AgentNames.Reviewer).Success("VERDICT: REVISE\n\nFindings: still wrong."));

        var result = await Build().RunAsync("Produce a report", null, default);

        Assert.Equal(2, result.ReviewIterations);
        Assert.False(result.ReviewApproved);
        // One initial review plus one per revision round.
        Assert.Equal(3, Agent(AgentNames.Reviewer).CallCount);
        Assert.Equal(3, Agent(AgentNames.Writer).CallCount);
    }

    [Fact]
    public async Task RunAsync_ReportsUnapprovedWorkAsCompleted_ButSaysItDidNotPass()
    {
        _options = new OrchestratorOptions { MaxReviewIterations = 1 };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer).Always(_ => Agent(AgentNames.Writer).Success("# The report"));
        Agent(AgentNames.Reviewer).Always(_ =>
            Agent(AgentNames.Reviewer).Success("VERDICT: REVISE\n\nFindings: still wrong."));

        var result = await Build().RunAsync("Produce a report", null, default);

        // Every task succeeded, so the run is Completed — but the caller is told the
        // deliverable never passed review rather than left to assume it did.
        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.False(result.ReviewApproved);
        Assert.Equal("# The report", result.FinalOutput);
    }

    [Fact]
    public async Task RunAsync_RunsNoRevisionRoundWhenTheLimitIsZero()
    {
        _options = new OrchestratorOptions { MaxReviewIterations = 0 };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Reviewer).ThenSucceeds("VERDICT: REVISE\n\nFindings: wrong.");

        var result = await Build().RunAsync("Produce a report", null, default);

        Assert.Equal(0, result.ReviewIterations);
        Assert.False(result.ReviewApproved);
        Assert.Equal(1, Agent(AgentNames.Writer).CallCount);
        Assert.Equal(1, Agent(AgentNames.Reviewer).CallCount);
    }

    [Fact]
    public async Task RunAsync_ReportsNoVerdictWhenThePlanHasNoReviewer()
    {
        Agent(AgentNames.Planner).ThenSucceeds("""
            { "goal": "g", "tasks": [
              { "id": "t1", "agent": "writer", "description": "Write it", "dependsOn": [] }
            ] }
            """);

        var result = await Build().RunAsync("Produce a report", null, default);

        Assert.Null(result.ReviewApproved);
        Assert.Equal(0, result.ReviewIterations);
    }

    [Fact]
    public async Task RunAsync_DoesNotActOnAVerdictWhenTheReviewerItselfFailed()
    {
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Reviewer).ThenFails(AgentFailure.Refused, false, "declined");

        var result = await Build().RunAsync("Produce a report", null, default);

        Assert.Null(result.ReviewApproved);
        Assert.Equal(0, result.ReviewIterations);
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal(1, Agent(AgentNames.Writer).CallCount);
    }

    [Fact]
    public async Task RunAsync_DoesNotReviseWhenTheReviewerDependsOnNothing()
    {
        // Nothing upstream to change, so another round would ask the same question and
        // get the same answer.
        Agent(AgentNames.Planner).ThenSucceeds("""
            { "goal": "g", "tasks": [
              { "id": "t1", "agent": "reviewer", "description": "Review the attached", "dependsOn": [] }
            ] }
            """);
        Agent(AgentNames.Reviewer).Always(_ =>
            Agent(AgentNames.Reviewer).Success("VERDICT: REVISE\n\nFindings: wrong."));

        var result = await Build().RunAsync("Review this", null, default);

        Assert.Equal(1, result.ReviewIterations);
        Assert.Equal(1, Agent(AgentNames.Reviewer).CallCount);
    }

    [Fact]
    public async Task RunAsync_RecordsOnlyTheFinalStateOfARevisedTask()
    {
        _options = new OrchestratorOptions { MaxReviewIterations = 1 };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer).ThenSucceeds("# Draft one").ThenSucceeds("# Draft two");
        Agent(AgentNames.Reviewer)
            .ThenSucceeds("VERDICT: REVISE\n\nFindings: wrong.")
            .ThenSucceeds("VERDICT: APPROVED");

        var result = await Build().RunAsync("Produce a report", null, default);

        // One row per task, showing where it ended up — not one row per attempt.
        Assert.Single(result.Executions, e => e.TaskId == "t1");
        Assert.Equal("# Draft two", result.Executions.Single(e => e.TaskId == "t1").Output);
    }

    [Fact]
    public async Task RunAsync_CountsTokensSpentOnRevisionRounds()
    {
        _options = new OrchestratorOptions { MaxReviewIterations = 1 };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer)
            .ThenSucceeds("# Draft one", 100, 100)
            .ThenSucceeds("# Draft two", 100, 100);
        Agent(AgentNames.Reviewer)
            .ThenSucceeds("VERDICT: REVISE", 50, 50)
            .ThenSucceeds("VERDICT: APPROVED", 50, 50);

        var result = await Build().RunAsync("Produce a report", null, default);

        // Planner 10+20, writer twice 200+200, reviewer twice 100+100: a revision round
        // is not free and the ledger must show it.
        Assert.Equal(10 + 200 + 100, result.InputTokens);
        Assert.Equal(20 + 200 + 100, result.OutputTokens);
    }

    [Fact]
    public async Task RunAsync_StopsRevisingWhenTheBudgetRunsOut()
    {
        _options = new OrchestratorOptions
        {
            MaxReviewIterations = 5,
            TotalTokenBudget = 10_000,
        };
        PlannerReturnsWriteThenReview();
        Agent(AgentNames.Writer).Always(_ =>
            Agent(AgentNames.Writer).Success("# Draft", 2_000, 2_000));
        Agent(AgentNames.Reviewer).Always(_ =>
            Agent(AgentNames.Reviewer).Success("VERDICT: REVISE\n\nFindings: wrong.", 500, 500));

        var result = await Build().RunAsync("Produce a report", null, default);

        // The loop stops on the budget rather than running all five rounds.
        Assert.True(result.ReviewIterations < 5, $"ran {result.ReviewIterations} rounds");
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("10000-token budget", result.FailureReason);
    }
}
