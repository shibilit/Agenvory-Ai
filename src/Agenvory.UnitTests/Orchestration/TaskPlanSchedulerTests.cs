using Agenvory.Application.Orchestration;

namespace Agenvory.UnitTests.Orchestration;

public class TaskPlanSchedulerTests
{
    private static PlanTask Task(string id, params string[] dependsOn) =>
        new(id, "researcher", $"Do {id}", dependsOn);

    private static IReadOnlyList<IReadOnlyList<string>> Levels(params PlanTask[] tasks) =>
        TaskPlanScheduler.BuildLevels(new TaskPlan("goal", tasks))
            .Select(level => (IReadOnlyList<string>)level.Select(t => t.Id).ToList())
            .ToList();

    [Fact]
    public void BuildLevels_PutsAChainInSeparateLevels()
    {
        var levels = Levels(Task("t1"), Task("t2", "t1"), Task("t3", "t2"));

        Assert.Equal([["t1"], ["t2"], ["t3"]], levels);
    }

    [Fact]
    public void BuildLevels_PutsIndependentTasksInOneLevel()
    {
        // This is what makes them run at the same time.
        var levels = Levels(Task("t1"), Task("t2"), Task("t3"));

        Assert.Single(levels);
        Assert.Equal(["t1", "t2", "t3"], levels[0]);
    }

    [Fact]
    public void BuildLevels_HandlesADiamond()
    {
        var levels = Levels(
            Task("t1"),
            Task("t2", "t1"),
            Task("t3", "t1"),
            Task("t4", "t2", "t3"));

        Assert.Equal([["t1"], ["t2", "t3"], ["t4"]], levels);
    }

    [Fact]
    public void BuildLevels_WaitsForEveryDependency_NotJustTheFirst()
    {
        // t3 depends on t1 and t2; t2 is itself downstream of t1, so t3 cannot share a
        // level with t2.
        var levels = Levels(Task("t1"), Task("t2", "t1"), Task("t3", "t1", "t2"));

        Assert.Equal([["t1"], ["t2"], ["t3"]], levels);
    }

    [Fact]
    public void BuildLevels_IsDeterministicWithinALevel()
    {
        var first = Levels(Task("b"), Task("a"), Task("c"));
        var second = Levels(Task("b"), Task("a"), Task("c"));

        // Declaration order, so two runs of the same plan read identically in the logs.
        Assert.Equal(["b", "a", "c"], first[0]);
        Assert.Equal(first, second);
    }

    [Fact]
    public void BuildLevels_IgnoresDeclarationOrderForCorrectness()
    {
        // A dependency declared after its dependent is still scheduled first.
        var levels = Levels(Task("t2", "t1"), Task("t1"));

        Assert.Equal([["t1"], ["t2"]], levels);
    }

    [Fact]
    public void BuildLevels_HandlesASingleTask()
    {
        Assert.Equal([["only"]], Levels(Task("only")));
    }

    [Fact]
    public void BuildLevels_ReturnsNothingForAnEmptyPlan()
    {
        Assert.Empty(TaskPlanScheduler.BuildLevels(new TaskPlan("goal", [])));
    }

    [Fact]
    public void BuildLevels_ThrowsOnACycle_BecauseValidationShouldHaveCaughtIt()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => Levels(Task("t1", "t2"), Task("t2", "t1")));

        Assert.Contains("Validate the plan first", exception.Message);
    }

    [Fact]
    public void BuildLevels_RejectsANullPlan()
    {
        Assert.Throws<ArgumentNullException>(() => TaskPlanScheduler.BuildLevels(null!));
    }
}
