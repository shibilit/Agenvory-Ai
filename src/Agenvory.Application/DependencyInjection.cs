using Agenvory.Application.Agents;
using Agenvory.Application.Agents.Analyst;
using Agenvory.Application.Agents.Automation;
using Agenvory.Application.Agents.Developer;
using Agenvory.Application.Agents.Planner;
using Agenvory.Application.Agents.Researcher;
using Agenvory.Application.Agents.Reviewer;
using Agenvory.Application.Agents.Writer;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Tools;
using Agenvory.Application.Orchestration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agenvory.Application;

/// <summary>
/// Registers the agent framework and the orchestrator.
/// </summary>
/// <remarks>
/// Scoped rather than singleton. The agents themselves are stateless — each turn's
/// state lives in the <see cref="AgentContext"/> passed in, and each run's state lives
/// inside the orchestrator call — but they resolve <see cref="IAIProvider"/>, which now
/// writes usage through a database context. A singleton may not depend on a scoped
/// service, and the request is the right lifetime for a unit of work.
/// </remarks>
public static class DependencyInjection
{
    /// <param name="configuration">
    /// Supplies the <c>Orchestrator</c> section. Omit it to accept the default limits.
    /// </param>
    public static IServiceCollection AddAgenvoryApplication(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var orchestratorOptions = services.AddOptions<OrchestratorOptions>()
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (configuration is not null)
        {
            orchestratorOptions.Bind(configuration.GetSection(OrchestratorOptions.SectionName));
        }

        // Replaced by Infrastructure when MCP configuration is present, so an agent
        // declaring only built-in tools behaves identically either way.
        services.TryAddSingleton<IAgentToolPolicy, DeclaredToolsOnlyPolicy>();

        services.AddScoped<TaskPlanValidator>();
        services.AddScoped<IAgentOrchestrator, AgentOrchestrator>();

        services.AddScoped<IAgent, PlannerAgent>();
        services.AddScoped<IAgent, ResearchAgent>();
        services.AddScoped<IAgent, AnalystAgent>();
        services.AddScoped<IAgent, DeveloperAgent>();
        services.AddScoped<IAgent, WriterAgent>();
        services.AddScoped<IAgent, ReviewerAgent>();
        services.AddScoped<IAgent, AutomationAgent>();

        services.AddScoped<IAgentRegistry, AgentRegistry>();

        return services;
    }
}
