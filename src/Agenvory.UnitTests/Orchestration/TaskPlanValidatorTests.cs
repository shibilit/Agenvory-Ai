using Agenvory.Application.Agents;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Orchestration;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.Options;

namespace Agenvory.UnitTests.Orchestration;

/// <summary>
/// A plan is model output. These are the checks that stop a bad one before it spends
/// anything.
/// </summary>
public class TaskPlanValidatorTests
{
    private static TaskPlanValidator CreateValidator(int maxTasks = 12)
    {
        var registry = new AgentRegistry(
            AgentNames.All.Select(name => (IAgent)new StubAgent(name)).ToList());

        return new TaskPlanValidator(
            registry,
            Options.Create(new OrchestratorOptions { MaxTasks = maxTasks }));
    }

    private static TaskPlan Plan(params PlanTask[] tasks) => new("Goal", tasks);

    private static PlanTask Task(string id, string agent, params string[] dependsOn) =>
        new(id, agent, $"Do {id}", dependsOn);

    [Fact]
    public void Validate_AcceptsAWellFormedPlan()
    {
        var result = CreateValidator().Validate(Plan(
            Task("t1", AgentNames.Researcher),
            Task("t2", AgentNames.Analyst, "t1"),
            Task("t3", AgentNames.Writer, "t2"),
            Task("t4", AgentNames.Reviewer, "t3")));

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_AcceptsABlankGoal()
    {
        // A missing goal does not affect execution, so it is not worth rejecting an
        // otherwise sound plan for.
        var result = CreateValidator().Validate(
            new TaskPlan("", [Task("t1", AgentNames.Writer)]));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_RejectsANullPlan()
    {
        var result = CreateValidator().Validate(null);

        Assert.False(result.IsValid);
        Assert.Contains("null", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsAnEmptyPlan()
    {
        var result = CreateValidator().Validate(Plan());

        Assert.False(result.IsValid);
        Assert.Contains("no tasks", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsAPlanOverTheTaskLimit()
    {
        // Rejected, not trimmed: dropping steps silently would produce a deliverable
        // missing part of what was asked for.
        var tasks = Enumerable.Range(1, 5)
            .Select(i => Task($"t{i}", AgentNames.Researcher))
            .ToArray();

        var result = CreateValidator(maxTasks: 4).Validate(Plan(tasks));

        Assert.False(result.IsValid);
        Assert.Contains("the limit is 4", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsAnUnknownAgent_AndNamesTheOnesThatExist()
    {
        var result = CreateValidator().Validate(Plan(Task("t1", "archivist")));

        Assert.False(result.IsValid);
        Assert.Contains("unknown agent 'archivist'", result.ErrorSummary);
        Assert.Contains("researcher", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsAPlanThatSchedulesThePlanner()
    {
        // The Planner wrote this plan. Scheduling it again is the first step of an
        // unbounded planning loop.
        var result = CreateValidator().Validate(Plan(Task("t1", AgentNames.Planner)));

        Assert.False(result.IsValid);
        Assert.Contains("assigns work to the planner", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsDuplicateIds()
    {
        var result = CreateValidator().Validate(Plan(
            Task("t1", AgentNames.Researcher),
            Task("t1", AgentNames.Writer)));

        Assert.False(result.IsValid);
        Assert.Contains("appears more than once", result.ErrorSummary);
    }

    [Fact]
    public void Validate_TreatsIdsAsCaseInsensitiveWhenDetectingDuplicates()
    {
        var result = CreateValidator().Validate(Plan(
            Task("Task-1", AgentNames.Researcher),
            Task("task-1", AgentNames.Writer)));

        Assert.False(result.IsValid);
        Assert.Contains("appears more than once", result.ErrorSummary);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_RejectsAMissingId(string id)
    {
        var result = CreateValidator().Validate(Plan(Task(id, AgentNames.Writer)));

        Assert.False(result.IsValid);
        Assert.Contains("no id", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsAMissingDescription()
    {
        var result = CreateValidator().Validate(Plan(
            new PlanTask("t1", AgentNames.Writer, "  ", [])));

        Assert.False(result.IsValid);
        Assert.Contains("no description", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsAMissingAgent()
    {
        var result = CreateValidator().Validate(Plan(new PlanTask("t1", "", "Do it", [])));

        Assert.False(result.IsValid);
        Assert.Contains("names no agent", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsADependencyThatIsNotInThePlan()
    {
        var result = CreateValidator().Validate(Plan(
            Task("t1", AgentNames.Writer, "t-missing")));

        Assert.False(result.IsValid);
        Assert.Contains("depends on 't-missing', which is not in the plan", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsASelfDependency()
    {
        var result = CreateValidator().Validate(Plan(Task("t1", AgentNames.Writer, "t1")));

        Assert.False(result.IsValid);
        Assert.Contains("depends on itself", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsATwoTaskCycle()
    {
        var result = CreateValidator().Validate(Plan(
            Task("t1", AgentNames.Researcher, "t2"),
            Task("t2", AgentNames.Writer, "t1")));

        Assert.False(result.IsValid);
        Assert.Contains("dependency cycle", result.ErrorSummary);
    }

    [Fact]
    public void Validate_RejectsALongerCycle_AndShowsThePath()
    {
        var result = CreateValidator().Validate(Plan(
            Task("t1", AgentNames.Researcher, "t3"),
            Task("t2", AgentNames.Analyst, "t1"),
            Task("t3", AgentNames.Writer, "t2")));

        Assert.False(result.IsValid);
        Assert.Contains("->", result.ErrorSummary);
        Assert.Contains("t1", result.ErrorSummary);
    }

    [Fact]
    public void Validate_AcceptsADiamond_WhichIsNotACycle()
    {
        // Two independent branches rejoining is exactly the shape parallel execution
        // exists for, so it must not be mistaken for a cycle.
        var result = CreateValidator().Validate(Plan(
            Task("t1", AgentNames.Researcher),
            Task("t2", AgentNames.Analyst, "t1"),
            Task("t3", AgentNames.Developer, "t1"),
            Task("t4", AgentNames.Writer, "t2", "t3")));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_ReportsEveryProblemAtOnce()
    {
        var result = CreateValidator().Validate(Plan(
            Task("t1", "archivist"),
            Task("t1", AgentNames.Writer, "nope")));

        Assert.False(result.IsValid);
        Assert.True(result.Errors.Count >= 3, result.ErrorSummary);
    }
}
