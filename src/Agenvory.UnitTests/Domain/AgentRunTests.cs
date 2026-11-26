using Agenvory.Domain.Entities;
using Agenvory.Domain.Enums;

namespace Agenvory.UnitTests.Domain;

public class AgentRunTests
{
    [Fact]
    public void NewRun_StartsPending_WithIdentityAndTimestamp()
    {
        var run = new AgentRun { UserInput = "Research five competitors." };

        Assert.NotEqual(Guid.Empty, run.Id);
        Assert.Equal(RunStatus.Pending, run.Status);
        Assert.Null(run.CompletedAt);
        Assert.NotEqual(default, run.CreatedAt);
    }

    [Fact]
    public void NewRun_HasNoExecutions_UntilTheOrchestratorPlansThem()
    {
        var run = new AgentRun();

        Assert.Empty(run.Executions);
    }

    [Fact]
    public void NewExecution_StartsPending_AtOrderZero()
    {
        var execution = new AgentExecution();

        Assert.Equal(ExecutionStatus.Pending, execution.Status);
        Assert.Equal(0, execution.ExecutionOrder);
    }

    [Fact]
    public void NewAgent_IsActive_ByDefault()
    {
        var agent = new Agent { Name = "Researcher", Role = "Research" };

        Assert.True(agent.IsActive);
        Assert.NotEqual(Guid.Empty, agent.Id);
    }
}
