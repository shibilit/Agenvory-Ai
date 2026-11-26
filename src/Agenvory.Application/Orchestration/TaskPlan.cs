namespace Agenvory.Application.Orchestration;

/// <summary>
/// A plan the Planner produced. It is model output, so nothing here is trusted until
/// <see cref="TaskPlanValidator"/> has passed it.
/// </summary>
public sealed record TaskPlan(
    string Goal,
    IReadOnlyList<PlanTask> Tasks
);

/// <summary>
/// One step in a plan.
/// </summary>
/// <param name="DependsOn">
/// Ids of tasks whose output this one needs. Tasks sharing no dependency path run at
/// the same time, so this is also what makes parallelism safe.
/// </param>
public sealed record PlanTask(
    string Id,
    string Agent,
    string Description,
    IReadOnlyList<string> DependsOn
);
