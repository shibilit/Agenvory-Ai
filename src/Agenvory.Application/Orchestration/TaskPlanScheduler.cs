namespace Agenvory.Application.Orchestration;

/// <summary>
/// Groups a validated plan into execution levels: every task in a level has all its
/// dependencies satisfied by earlier levels, so a level can run in parallel.
/// </summary>
public static class TaskPlanScheduler
{
    /// <summary>
    /// Kahn's algorithm, emitting one level per round rather than a flat order, so the
    /// orchestrator can see what is safe to run at the same time.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The plan has a cycle. Validate before scheduling — reaching here with a cycle is
    /// a programming error, not bad model output.
    /// </exception>
    public static IReadOnlyList<IReadOnlyList<PlanTask>> BuildLevels(TaskPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var remaining = plan.Tasks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var satisfied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var levels = new List<IReadOnlyList<PlanTask>>();

        // Position in the plan, so ordering inside a level is deterministic and logs
        // read the same way twice.
        var declarationOrder = plan.Tasks
            .Select((task, index) => (task.Id, index))
            .ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.OrdinalIgnoreCase);

        while (remaining.Count > 0)
        {
            var ready = remaining.Values
                .Where(task => task.DependsOn.All(satisfied.Contains))
                .OrderBy(task => declarationOrder[task.Id])
                .ToList();

            if (ready.Count == 0)
            {
                throw new InvalidOperationException(
                    "The plan cannot be scheduled: the remaining tasks form a dependency " +
                    $"cycle ({string.Join(", ", remaining.Keys)}). Validate the plan first.");
            }

            levels.Add(ready);

            foreach (var task in ready)
            {
                remaining.Remove(task.Id);
                satisfied.Add(task.Id);
            }
        }

        return levels;
    }
}
