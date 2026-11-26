using Agenvory.Application.Interfaces;
using Microsoft.Extensions.Options;

namespace Agenvory.Application.Orchestration;

/// <summary>
/// Checks a model-generated plan before anything runs.
/// </summary>
/// <remarks>
/// A plan is model output. Executing one unchecked means letting a model decide how
/// many agent calls to make, in what order, against agents that may not exist. Every
/// check here is about something that would otherwise fail — or spend — mid-run.
/// </remarks>
public sealed class TaskPlanValidator
{
    private readonly IAgentRegistry _registry;
    private readonly OrchestratorOptions _options;

    public TaskPlanValidator(IAgentRegistry registry, IOptions<OrchestratorOptions> options)
    {
        _registry = registry;
        _options = options.Value;
    }

    public PlanValidationResult Validate(TaskPlan? plan)
    {
        var errors = new List<string>();

        if (plan is null)
        {
            return new PlanValidationResult(false, ["The plan is null."]);
        }

        if (plan.Tasks.Count == 0)
        {
            return new PlanValidationResult(false, ["The plan contains no tasks."]);
        }

        if (plan.Tasks.Count > _options.MaxTasks)
        {
            errors.Add(
                $"The plan has {plan.Tasks.Count} tasks; the limit is {_options.MaxTasks}.");
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var task in plan.Tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id))
            {
                errors.Add("A task has no id.");
                continue;
            }

            if (!seenIds.Add(task.Id))
            {
                // Duplicate ids make dependsOn ambiguous — which task did it mean?
                errors.Add($"Task id '{task.Id}' appears more than once.");
            }

            if (string.IsNullOrWhiteSpace(task.Description))
            {
                errors.Add($"Task '{task.Id}' has no description, so no agent could act on it.");
            }

            if (string.IsNullOrWhiteSpace(task.Agent))
            {
                errors.Add($"Task '{task.Id}' names no agent.");
            }
            else if (!_registry.Contains(task.Agent))
            {
                var known = string.Join(", ", _registry.Definitions.Select(d => d.Name));
                errors.Add($"Task '{task.Id}' names unknown agent '{task.Agent}'. Known: {known}.");
            }
            else if (string.Equals(task.Agent, AgentNames.Planner, StringComparison.OrdinalIgnoreCase))
            {
                // The Planner produced this plan. A plan that schedules the Planner
                // again is the first step of an unbounded planning loop.
                errors.Add($"Task '{task.Id}' assigns work to the planner, which is not allowed.");
            }

            if (task.DependsOn.Contains(task.Id, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"Task '{task.Id}' depends on itself.");
            }
        }

        foreach (var task in plan.Tasks)
        {
            foreach (var dependency in task.DependsOn)
            {
                if (!seenIds.Contains(dependency))
                {
                    errors.Add(
                        $"Task '{task.Id}' depends on '{dependency}', which is not in the plan.");
                }
            }
        }

        // Only worth checking once ids and references are sound; otherwise the walk
        // reports confusing cycles through ids that do not exist.
        if (errors.Count == 0)
        {
            var cycle = FindCycle(plan);

            if (cycle is not null)
            {
                errors.Add($"The plan has a dependency cycle: {string.Join(" -> ", cycle)}.");
            }
        }

        return new PlanValidationResult(errors.Count == 0, errors);
    }

    /// <summary>
    /// Depth-first walk returning the first cycle found, as a readable path, or null.
    /// </summary>
    private static IReadOnlyList<string>? FindCycle(TaskPlan plan)
    {
        var byId = plan.Tasks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var path = new List<string>();

        foreach (var task in plan.Tasks)
        {
            var cycle = Walk(task.Id);

            if (cycle is not null)
            {
                return cycle;
            }
        }

        return null;

        IReadOnlyList<string>? Walk(string id)
        {
            if (state.TryGetValue(id, out var visitState))
            {
                if (visitState == 1)
                {
                    // Back edge: trim the path to where this id first appeared.
                    var start = path.FindIndex(
                        entry => string.Equals(entry, id, StringComparison.OrdinalIgnoreCase));

                    return path[(start < 0 ? 0 : start)..].Append(id).ToList();
                }

                return null;
            }

            state[id] = 1;
            path.Add(id);

            if (byId.TryGetValue(id, out var task))
            {
                foreach (var dependency in task.DependsOn)
                {
                    var cycle = Walk(dependency);

                    if (cycle is not null)
                    {
                        return cycle;
                    }
                }
            }

            path.RemoveAt(path.Count - 1);
            state[id] = 2;

            return null;
        }
    }
}

public sealed record PlanValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public string ErrorSummary => string.Join(" ", Errors);
}
