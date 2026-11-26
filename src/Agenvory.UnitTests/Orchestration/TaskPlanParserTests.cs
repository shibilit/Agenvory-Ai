using Agenvory.Application.Orchestration;

namespace Agenvory.UnitTests.Orchestration;

public class TaskPlanParserTests
{
    private const string ValidPlan = """
        {
          "goal": "Compare gym software",
          "tasks": [
            { "id": "task-1", "agent": "researcher", "description": "Find vendors", "dependsOn": [] },
            { "id": "task-2", "agent": "writer", "description": "Write it up", "dependsOn": ["task-1"] }
          ]
        }
        """;

    [Fact]
    public void Parse_ReadsABarePlan()
    {
        var result = TaskPlanParser.Parse(ValidPlan);

        Assert.True(result.Success);
        Assert.Equal("Compare gym software", result.Plan!.Goal);
        Assert.Equal(2, result.Plan.Tasks.Count);
        Assert.Equal("task-1", result.Plan.Tasks[0].Id);
        Assert.Equal("researcher", result.Plan.Tasks[0].Agent);
        Assert.Equal(["task-1"], result.Plan.Tasks[1].DependsOn);
    }

    [Fact]
    public void Parse_ToleratesAMarkdownCodeFence()
    {
        // The Planner is told to return bare JSON, but a model is not a parser
        // guarantee. Failing a usable plan over a code fence would be needless.
        var result = TaskPlanParser.Parse($"```json\n{ValidPlan}\n```");

        Assert.True(result.Success);
        Assert.Equal(2, result.Plan!.Tasks.Count);
    }

    [Fact]
    public void Parse_ToleratesProseAroundTheObject()
    {
        var result = TaskPlanParser.Parse(
            $"Here is the plan you asked for:\n\n{ValidPlan}\n\nLet me know if that works.");

        Assert.True(result.Success);
        Assert.Equal("Compare gym software", result.Plan!.Goal);
    }

    [Fact]
    public void Parse_StopsAtTheFirstBalancedObject_SoTrailingTextIsNotDraggedIn()
    {
        var result = TaskPlanParser.Parse($"{ValidPlan}\n\n{{ this is not json");

        Assert.True(result.Success);
    }

    [Fact]
    public void Parse_IgnoresBracesInsideStrings()
    {
        var result = TaskPlanParser.Parse("""
            {
              "goal": "Handle {braces} and \"quotes\" in text",
              "tasks": [
                { "id": "t1", "agent": "writer", "description": "Write about {this}", "dependsOn": [] }
              ]
            }
            """);

        Assert.True(result.Success);
        Assert.Equal("Handle {braces} and \"quotes\" in text", result.Plan!.Goal);
        Assert.Equal("Write about {this}", result.Plan.Tasks[0].Description);
    }

    [Fact]
    public void Parse_LowercasesAgentNamesAndTrimsIds()
    {
        var result = TaskPlanParser.Parse("""
            { "goal": "g", "tasks": [
              { "id": " task-1 ", "agent": "Researcher", "description": " Find things ", "dependsOn": [] }
            ] }
            """);

        Assert.Equal("task-1", result.Plan!.Tasks[0].Id);
        Assert.Equal("researcher", result.Plan.Tasks[0].Agent);
        Assert.Equal("Find things", result.Plan.Tasks[0].Description);
    }

    [Fact]
    public void Parse_DropsBlankDependencyEntries()
    {
        var result = TaskPlanParser.Parse("""
            { "goal": "g", "tasks": [
              { "id": "t1", "agent": "writer", "description": "d", "dependsOn": ["", "  ", "t0"] }
            ] }
            """);

        Assert.Equal(["t0"], result.Plan!.Tasks[0].DependsOn);
    }

    [Fact]
    public void Parse_AcceptsAMissingDependsOnAsNoDependencies()
    {
        var result = TaskPlanParser.Parse("""
            { "goal": "g", "tasks": [ { "id": "t1", "agent": "writer", "description": "d" } ] }
            """);

        Assert.True(result.Success);
        Assert.Empty(result.Plan!.Tasks[0].DependsOn);
    }

    [Fact]
    public void Parse_AcceptsAMissingTasksArrayAsAnEmptyPlan()
    {
        // Shape is the parser's business; emptiness is the validator's.
        var result = TaskPlanParser.Parse("""{ "goal": "g" }""");

        Assert.True(result.Success);
        Assert.Empty(result.Plan!.Tasks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_FailsOnEmptyOutput(string? output)
    {
        var result = TaskPlanParser.Parse(output);

        Assert.False(result.Success);
        Assert.Contains("no output", result.Error);
    }

    [Fact]
    public void Parse_FailsWhenThereIsNoJsonAtAll()
    {
        var result = TaskPlanParser.Parse("I cannot produce a plan for that request.");

        Assert.False(result.Success);
        Assert.Contains("no JSON object", result.Error);
        Assert.Contains("I cannot produce a plan", result.Error);
    }

    [Fact]
    public void Parse_FailsOnAnUnbalancedObject_AsATruncatedReplyWouldProduce()
    {
        var result = TaskPlanParser.Parse("""{ "goal": "g", "tasks": [ { "id": "t1" """);

        Assert.False(result.Success);
        Assert.Contains("no JSON object", result.Error);
    }

    [Fact]
    public void Parse_FailsOnMalformedJson()
    {
        var result = TaskPlanParser.Parse("""{ "goal": "g", "tasks": [ 12345 ] }""");

        Assert.False(result.Success);
        Assert.Contains("could not be read", result.Error);
    }

    [Fact]
    public void Parse_TruncatesTheExcerptItQuotesBack()
    {
        var result = TaskPlanParser.Parse(new string('x', 5_000));

        Assert.False(result.Success);
        Assert.True(result.Error!.Length < 400);
    }
}
