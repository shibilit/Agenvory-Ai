using Agenvory.Application;
using Agenvory.Application.Agents.Reviewer;
using Agenvory.Application.Interfaces;
using Agenvory.UnitTests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Agenvory.UnitTests.Agents;

/// <summary>
/// Invariants every built-in agent must hold. These catch the mistakes that are easy
/// to make when adding the eighth agent: a copied prompt, a name that no task plan can
/// reference, a tool permission that is a typo.
/// </summary>
public class BuiltInAgentsTests
{
    private static IAgentRegistry BuildRegistry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IAIProvider>(new RecordingAIProvider());
        services.AddAgenvoryApplication();

        return services.BuildServiceProvider().GetRequiredService<IAgentRegistry>();
    }

    private static readonly IReadOnlyList<AgentDefinition> Definitions =
        BuildRegistry().Definitions;

    [Fact]
    public void EveryNameInAgentNames_HasARegisteredAgent()
    {
        var registered = Definitions.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var name in AgentNames.All)
        {
            Assert.Contains(name, registered);
        }
    }

    [Fact]
    public void EveryRegisteredAgent_IsNamedInAgentNames()
    {
        // A plan can only reference agents by these constants, so an agent outside the
        // list would be unreachable through the orchestrator.
        foreach (var definition in Definitions)
        {
            Assert.Contains(definition.Name, AgentNames.All);
        }
    }

    [Fact]
    public void AgentNames_AreLowercaseAndUnique()
    {
        Assert.Equal(AgentNames.All.Count, AgentNames.All.Distinct().Count());

        foreach (var name in AgentNames.All)
        {
            Assert.Equal(name.ToLowerInvariant(), name);
        }
    }

    [Fact]
    public void EveryAgent_HasASubstantialSystemPrompt()
    {
        foreach (var definition in Definitions)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(definition.SystemPrompt),
                $"{definition.Name} has no system prompt.");

            Assert.True(
                definition.SystemPrompt.Length > 200,
                $"{definition.Name}'s prompt is too thin to define a role.");
        }
    }

    [Fact]
    public void NoTwoAgents_ShareASystemPrompt()
    {
        var prompts = Definitions.Select(d => d.SystemPrompt).ToList();

        Assert.Equal(prompts.Count, prompts.Distinct().Count());
    }

    [Fact]
    public void EveryAgent_HasARoleAndDescription()
    {
        foreach (var definition in Definitions)
        {
            Assert.False(string.IsNullOrWhiteSpace(definition.Role), definition.Name);
            Assert.False(string.IsNullOrWhiteSpace(definition.Description), definition.Name);
        }
    }

    [Fact]
    public void EveryToolPermission_NamesAKnownTool()
    {
        var known = typeof(ToolNames)
            .GetFields()
            .Where(f => f is { IsLiteral: true, FieldType.Name: nameof(String) })
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var definition in Definitions)
        {
            foreach (var tool in definition.AllowedTools)
            {
                Assert.Contains(tool, known);
            }
        }
    }

    [Fact]
    public void OnlyTheAutomationAgent_CanCauseSideEffectsNeedingApproval()
    {
        var needApproval = Definitions
            .Where(d => d.RequiresApproval)
            .Select(d => d.Name)
            .ToList();

        Assert.Equal([AgentNames.Automation], needApproval);
    }

    [Fact]
    public void TheDeveloperAgent_CannotReachAShellOrWriteToTheDatabase()
    {
        var developer = Definitions.Single(d => d.Name == AgentNames.Developer);

        Assert.DoesNotContain(ToolNames.HttpRequest, developer.AllowedTools);
        Assert.DoesNotContain(ToolNames.DatabaseQuery, developer.AllowedTools);
        Assert.DoesNotContain(ToolNames.SendEmail, developer.AllowedTools);
    }

    [Fact]
    public void AgentsThatOnlyReason_HoldNoToolPermissions()
    {
        foreach (var name in new[] { AgentNames.Planner, AgentNames.Writer, AgentNames.Reviewer })
        {
            Assert.Empty(Definitions.Single(d => d.Name == name).AllowedTools);
        }
    }

    [Fact]
    public void EveryAgent_HasABoundedTimeoutAndTokenCeiling()
    {
        foreach (var definition in Definitions)
        {
            Assert.InRange(definition.TimeoutSeconds, 30, 900);
            Assert.NotNull(definition.MaxTokens);
            Assert.InRange(definition.MaxTokens!.Value, 1_000, 32_000);
        }
    }

    [Fact]
    public void TheWriter_HasTheLargestOutputBudget()
    {
        // The report is the deliverable; it is the one output that must not be cut off.
        var writer = Definitions.Single(d => d.Name == AgentNames.Writer);

        Assert.All(
            Definitions.Where(d => d.Name != AgentNames.Writer),
            other => Assert.True(other.MaxTokens <= writer.MaxTokens));
    }

    [Fact]
    public void EveryAgent_UsesTheConfiguredDefaultModel()
    {
        // Choosing a cheaper model per agent is the operator's decision, not a default
        // baked into the code.
        foreach (var definition in Definitions)
        {
            Assert.Null(definition.Model);
        }
    }

    [Fact]
    public void TheReviewerPrompt_DefinesBothVerdictTokensItIsParsedFor()
    {
        var reviewer = Definitions.Single(d => d.Name == AgentNames.Reviewer);

        Assert.Contains($"VERDICT: {ReviewerAgent.ApprovedVerdict}", reviewer.SystemPrompt);
        Assert.Contains($"VERDICT: {ReviewerAgent.ReviseVerdict}", reviewer.SystemPrompt);
    }

    [Fact]
    public void ThePlannerPrompt_NamesEveryAgentItCanAssignWorkTo()
    {
        var planner = Definitions.Single(d => d.Name == AgentNames.Planner);

        // A plan naming an agent the Planner was never told about would fail validation
        // at run time, so the prompt and the registry must agree.
        foreach (var name in AgentNames.All.Where(n => n != AgentNames.Planner))
        {
            Assert.Contains(name, planner.SystemPrompt);
        }
    }

    [Fact]
    public void Definitions_AreListedInPipelineOrder()
    {
        Assert.Equal(AgentNames.All, Definitions.Select(d => d.Name).ToList());
    }
}
