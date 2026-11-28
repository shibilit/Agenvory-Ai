using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Agenvory.Application.Interfaces;
using Agenvory.Application.Memories;
using Agenvory.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agenvory.Application.Orchestration;

/// <inheritdoc cref="IAgentOrchestrator"/>
public sealed class AgentOrchestrator : IAgentOrchestrator
{
    /// <summary>Execution id used for the planning call, which is not a plan task.</summary>
    public const string PlanningTaskId = "plan";

    private readonly IAgentRegistry _registry;
    private readonly TaskPlanValidator _validator;
    private readonly OrchestratorOptions _options;
    private readonly IMemoryService? _memory;
    private readonly IRunProgressSink? _progress;
    private readonly ILogger<AgentOrchestrator> _logger;

    /// <param name="memory">
    /// Optional. Null means this deployment has no memory store, and a run then behaves
    /// exactly as it did before memory existed — recall is an addition to a run, not a
    /// dependency of one.
    /// </param>
    /// <param name="progress">
    /// Optional. Null means nobody is being told what the run is doing, which changes
    /// nothing about what it does.
    /// </param>
    public AgentOrchestrator(
        IAgentRegistry registry,
        TaskPlanValidator validator,
        IOptions<OrchestratorOptions> options,
        ILogger<AgentOrchestrator> logger,
        IMemoryService? memory = null,
        IRunProgressSink? progress = null)
    {
        _registry = registry;
        _validator = validator;
        _options = options.Value;
        _logger = logger;
        _memory = memory;
        _progress = progress;
    }

    /// <summary>
    /// Reports progress, and never lets reporting it matter.
    /// </summary>
    /// <remarks>
    /// Every failure is swallowed at debug. A watcher that missed an update can re-read
    /// the run; a run that failed because a notification could not be delivered has lost
    /// work for no reason at all. Called from inside <c>Parallel.ForEachAsync</c>, so an
    /// implementation has to be safe to call concurrently.
    /// </remarks>
    private async Task ReportAsync(RunProgress progress, CancellationToken cancellationToken)
    {
        if (_progress is null)
        {
            return;
        }

        try
        {
            await _progress.PublishAsync(progress, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run is being cancelled; it is not this method's business to say so.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                ex, "Could not publish {Stage} for run {RunId}.", progress.Stage, progress.RunId);
        }
    }

    public Task<PlanResult> PlanAsync(
        string userRequest,
        Guid? runId,
        CancellationToken cancellationToken) =>
        PlanAsync(userRequest, runId, recalled: null, cancellationToken);

    /// <summary>
    /// Produces the plan, optionally with this organization's recalled memories in front
    /// of the Planner.
    /// </summary>
    /// <remarks>
    /// The Planner is the agent that gains most from memory: knowing a competitor list was
    /// already compiled last month is the difference between a plan that researches it
    /// again and one that does not. The standalone <c>POST /runs/plan</c> endpoint passes
    /// nothing, so a plan preview stays a single model call with no database read.
    /// </remarks>
    private async Task<PlanResult> PlanAsync(
        string userRequest,
        Guid? runId,
        IReadOnlyList<StoredMemory>? recalled,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userRequest);

        var id = runId ?? Guid.NewGuid();
        var stopwatch = Stopwatch.StartNew();

        var planner = _registry.Get(AgentNames.Planner);
        var plannerResult = await planner.ExecuteAsync(
            AgentContext.ForRequest(userRequest, id) with { RecalledMemories = recalled },
            cancellationToken);

        stopwatch.Stop();

        if (!plannerResult.Success)
        {
            return new PlanResult(
                id, false, null,
                [$"The planner could not produce a plan: {plannerResult.FailureReason}"],
                plannerResult.Output,
                plannerResult.InputTokens, plannerResult.OutputTokens,
                stopwatch.ElapsedMilliseconds, plannerResult.Model);
        }

        var parsed = TaskPlanParser.Parse(plannerResult.Output);

        if (!parsed.Success)
        {
            _logger.LogWarning(
                "Run {RunId}: the planner's output could not be parsed. {Error}",
                id, parsed.Error);

            return new PlanResult(
                id, false, null, [parsed.Error!], plannerResult.Output,
                plannerResult.InputTokens, plannerResult.OutputTokens,
                stopwatch.ElapsedMilliseconds, plannerResult.Model);
        }

        var validation = _validator.Validate(parsed.Plan);

        if (!validation.IsValid)
        {
            _logger.LogWarning(
                "Run {RunId}: the plan failed validation. {Errors}",
                id, validation.ErrorSummary);

            return new PlanResult(
                id, false, parsed.Plan, validation.Errors, plannerResult.Output,
                plannerResult.InputTokens, plannerResult.OutputTokens,
                stopwatch.ElapsedMilliseconds, plannerResult.Model);
        }

        _logger.LogInformation(
            "Run {RunId}: plan accepted with {TaskCount} tasks.",
            id, parsed.Plan!.Tasks.Count);

        return new PlanResult(
            id, true, parsed.Plan, [], plannerResult.Output,
            plannerResult.InputTokens, plannerResult.OutputTokens,
            stopwatch.ElapsedMilliseconds, plannerResult.Model);
    }

    public async Task<RunResult> RunAsync(
        string userRequest,
        Guid? runId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userRequest);

        var id = runId ?? Guid.NewGuid();
        var stopwatch = Stopwatch.StartNew();

        using var runTimeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(_options.RunTimeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, runTimeout.Token);

        var state = new RunState(id, userRequest);

        try
        {
            return await ExecuteRunAsync(state, stopwatch, linked.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled the run; that is their decision, not a failure.
            stopwatch.Stop();
            _logger.LogInformation("Run {RunId} cancelled by the caller.", id);
            throw;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            _logger.LogWarning(
                "Run {RunId} exceeded its {TimeoutSeconds}s limit.",
                id, _options.RunTimeoutSeconds);

            return state.ToResult(
                RunStatus.Failed,
                stopwatch.ElapsedMilliseconds,
                $"The run exceeded its {_options.RunTimeoutSeconds}s limit.");
        }
    }

    /// <summary>
    /// Recalls what this organization knows that bears on the request. Once per run.
    /// </summary>
    /// <remarks>
    /// A failure here is logged and the run continues without memory. Recall makes a run
    /// better informed; it is not an input the run cannot proceed without, and failing a
    /// request the model could have answered because a search query errored would be the
    /// wrong trade. The run's output then simply reflects what it was given — which is why
    /// the miss is logged at warning rather than swallowed quietly.
    /// </remarks>
    private async Task<IReadOnlyList<StoredMemory>?> RecallAsync(
        RunState state,
        CancellationToken cancellationToken)
    {
        if (_memory is null)
        {
            return null;
        }

        try
        {
            var matches = await _memory.RecallAsync(
                new MemoryQuery(state.UserRequest), cancellationToken);

            if (matches.Count == 0)
            {
                return null;
            }

            _logger.LogInformation(
                "Run {RunId}: recalled {Count} memories.", state.RunId, matches.Count);

            return matches.Select(m => m.Memory).ToList();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex, "Run {RunId}: memory recall failed; continuing without it.", state.RunId);
            return null;
        }
    }

    private async Task<RunResult> ExecuteRunAsync(
        RunState state,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        await ReportAsync(
            new RunProgress(
                state.RunId, RunStage.Started,
                Status: nameof(RunStatus.Running),
                Detail: "A worker picked up this run."),
            cancellationToken);

        state.RecalledMemories = await RecallAsync(state, cancellationToken);

        await ReportAsync(
            new RunProgress(
                state.RunId, RunStage.Planning,
                Agent: AgentNames.Planner,
                Status: nameof(RunStatus.Running),
                Detail: state.RecalledMemories is { Count: > 0 } recalled
                    ? $"Planning, with {recalled.Count} recalled memories."
                    : "Planning."),
            cancellationToken);

        var plan = await PlanAsync(
            state.UserRequest, state.RunId, state.RecalledMemories, cancellationToken);

        state.Record(new TaskExecution(
            TaskId: PlanningTaskId,
            Agent: AgentNames.Planner,
            Description: "Produce the task plan.",
            Status: plan.Success ? ExecutionStatus.Completed : ExecutionStatus.Failed,
            Order: state.NextOrder(),
            Output: plan.Plan is null ? plan.RawPlannerOutput ?? string.Empty : string.Empty,
            FailureReason: plan.Success ? null : string.Join(" ", plan.Errors),
            InputTokens: plan.InputTokens,
            OutputTokens: plan.OutputTokens,
            Model: plan.Model,
            DurationMs: plan.DurationMs,
            Attempts: 1));

        state.AddTokens(plan.InputTokens, plan.OutputTokens);

        if (!plan.Success)
        {
            stopwatch.Stop();
            return state.ToResult(
                RunStatus.Failed,
                stopwatch.ElapsedMilliseconds,
                string.Join(" ", plan.Errors));
        }

        state.Plan = plan.Plan;
        state.Goal = string.IsNullOrWhiteSpace(plan.Plan!.Goal)
            ? state.UserRequest
            : plan.Plan.Goal;

        var levels = TaskPlanScheduler.BuildLevels(plan.Plan);

        _logger.LogInformation(
            "Run {RunId}: executing {TaskCount} tasks across {LevelCount} levels.",
            state.RunId, plan.Plan.Tasks.Count, levels.Count);

        await ReportAsync(
            new RunProgress(
                state.RunId, RunStage.Planned,
                Status: nameof(RunStatus.Running),
                Detail: $"{plan.Plan.Tasks.Count} tasks across {levels.Count} levels.",
                CompletedTasks: 0,
                TotalTasks: plan.Plan.Tasks.Count,
                TotalTokens: state.TotalTokens),
            cancellationToken);

        foreach (var level in levels)
        {
            await Parallel.ForEachAsync(
                level,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = _options.MaxParallelTasks,
                    CancellationToken = cancellationToken,
                },
                async (task, token) => await RunTaskAsync(state, task, token));
        }

        if (state.Plan!.Tasks.Any(t => t.Agent == AgentNames.Reviewer))
        {
            await ReportAsync(
                new RunProgress(
                    state.RunId, RunStage.Reviewing,
                    Agent: AgentNames.Reviewer,
                    Status: nameof(RunStatus.Running),
                    Detail: "Reviewing the deliverable.",
                    TotalTokens: state.TotalTokens),
                cancellationToken);
        }

        var reviewIterations = await RunReviewLoopAsync(state, cancellationToken);

        stopwatch.Stop();

        var failed = state.Executions.Values
            .Where(e => e.Status == ExecutionStatus.Failed)
            .ToList();

        // A run cut short by the budget did not finish its plan, so it is not
        // Completed — reporting otherwise would present a partial deliverable as whole.
        var status = failed.Count > 0 || state.BudgetExhausted
            ? RunStatus.Failed
            : RunStatus.Completed;

        var failureReason = state.BudgetExhausted
            ? $"The run reached its {_options.TotalTokenBudget}-token budget."
            : failed.Count > 0
                ? string.Join(
                    " ",
                    failed.Select(e => $"Task '{e.TaskId}' ({e.Agent}) failed: {e.FailureReason}"))
                : null;

        _logger.LogInformation(
            "Run {RunId} finished as {Status} in {DurationMs}ms using {TotalTokens} tokens.",
            state.RunId, status, stopwatch.ElapsedMilliseconds, state.TotalTokens);

        await ReportAsync(
            new RunProgress(
                state.RunId, RunStage.Finished,
                Status: status.ToString(),
                Detail: failureReason ?? "Finished.",
                CompletedTasks: state.FinishedTaskCount,
                TotalTasks: state.Plan?.Tasks.Count,
                TotalTokens: state.TotalTokens),
            cancellationToken);

        return state.ToResult(
            status, stopwatch.ElapsedMilliseconds, failureReason, reviewIterations);
    }

    private async Task RunTaskAsync(RunState state, PlanTask task, CancellationToken cancellationToken)
    {
        var order = state.NextOrder();

        var blockers = task.DependsOn
            .Where(dependency => !state.Succeeded(dependency))
            .ToList();

        if (blockers.Count > 0)
        {
            // Running a task whose inputs never arrived would produce confident output
            // built on nothing.
            await RecordAndReportAsync(
                state,
                new TaskExecution(
                    task.Id, task.Agent, task.Description, ExecutionStatus.Skipped, order,
                    string.Empty,
                    $"Skipped: depends on {string.Join(", ", blockers)}, which did not complete."),
                cancellationToken);

            return;
        }

        if (state.WouldExceedBudget(_options.TotalTokenBudget))
        {
            state.BudgetExhausted = true;

            await RecordAndReportAsync(
                state,
                new TaskExecution(
                    task.Id, task.Agent, task.Description, ExecutionStatus.Skipped, order,
                    string.Empty,
                    $"Skipped: the run reached its {_options.TotalTokenBudget}-token budget."),
                cancellationToken);

            return;
        }

        await ReportAsync(
            new RunProgress(
                state.RunId, RunStage.TaskStarted,
                TaskId: task.Id,
                Agent: task.Agent,
                Status: nameof(ExecutionStatus.Running),
                Detail: task.Description,
                CompletedTasks: state.FinishedTaskCount,
                TotalTasks: state.Plan?.Tasks.Count,
                TotalTokens: state.TotalTokens),
            cancellationToken);

        var agent = _registry.Get(task.Agent);
        var execution = await ExecuteWithRetryAsync(
            state, task, agent, order, state.BuildPreviousResults(task), cancellationToken);

        await RecordAndReportAsync(state, execution, cancellationToken);
    }

    /// <summary>
    /// Records a task's outcome, then reports it. In that order, always.
    /// </summary>
    /// <remarks>
    /// A skipped task is reported too. "Nothing more happened" and "this task was
    /// skipped because its dependency failed" look identical to a watcher otherwise, and
    /// the second is the one worth seeing.
    /// </remarks>
    private async Task RecordAndReportAsync(
        RunState state,
        TaskExecution execution,
        CancellationToken cancellationToken)
    {
        state.Record(execution);

        await ReportAsync(
            new RunProgress(
                state.RunId, RunStage.TaskFinished,
                TaskId: execution.TaskId,
                Agent: execution.Agent,
                Status: execution.Status.ToString(),
                Detail: execution.FailureReason ?? execution.Description,
                CompletedTasks: state.FinishedTaskCount,
                TotalTasks: state.Plan?.Tasks.Count,
                TotalTokens: state.TotalTokens),
            cancellationToken);
    }

    private async Task<TaskExecution> ExecuteWithRetryAsync(
        RunState state,
        PlanTask task,
        IAgent agent,
        int order,
        string previousResults,
        CancellationToken cancellationToken)
    {
        var attempts = 0;
        AgentResult result;

        while (true)
        {
            attempts++;

            result = await agent.ExecuteAsync(
                new AgentContext(
                    RunId: state.RunId,
                    UserRequest: task.Description,
                    PreviousResults: previousResults,
                    SharedData: new Dictionary<string, string>
                    {
                        // Context for the sub-task. The task description is what directs
                        // the agent; this is here so it knows what the run is for.
                        ["original_request"] = state.UserRequest,
                        ["goal"] = state.Goal,
                    },
                    // The same recall for every task in the run, fetched once. Recalling
                    // per task would multiply the queries and give each step a different
                    // view of what the organization knows, which makes a run's output
                    // harder to account for afterwards.
                    RecalledMemories: state.RecalledMemories),
                cancellationToken);

            state.AddTokens(result.InputTokens, result.OutputTokens);

            if (result.Success || !result.Retryable || attempts > _options.MaxRetriesPerTask)
            {
                break;
            }

            _logger.LogWarning(
                "Run {RunId}: task '{TaskId}' ({Agent}) failed retryably on attempt " +
                "{Attempt}; retrying. {FailureReason}",
                state.RunId, task.Id, task.Agent, attempts, result.FailureReason);
        }

        return new TaskExecution(
            TaskId: task.Id,
            Agent: task.Agent,
            Description: task.Description,
            Status: result.Success ? ExecutionStatus.Completed : ExecutionStatus.Failed,
            Order: order,
            Output: result.Output,
            FailureReason: result.FailureReason,
            InputTokens: result.InputTokens,
            OutputTokens: result.OutputTokens,
            Model: result.Model,
            DurationMs: result.DurationMs,
            Attempts: attempts);
    }

    /// <summary>
    /// Runs the Reviewer's verdict loop: on REVISE, re-runs the tasks the reviewer
    /// depends on with its feedback attached, then reviews again.
    /// </summary>
    /// <remarks>
    /// Bounded by <see cref="OrchestratorOptions.MaxReviewIterations"/>. A Reviewer that
    /// never approves costs a fixed number of rounds, not an unbounded loop.
    /// </remarks>
    private async Task<int> RunReviewLoopAsync(RunState state, CancellationToken cancellationToken)
    {
        var reviewerTask = state.Plan!.Tasks.LastOrDefault(
            t => string.Equals(t.Agent, AgentNames.Reviewer, StringComparison.OrdinalIgnoreCase));

        if (reviewerTask is null)
        {
            return 0;
        }

        var iterations = 0;

        while (true)
        {
            if (!state.Executions.TryGetValue(reviewerTask.Id, out var review)
                || review.Status != ExecutionStatus.Completed)
            {
                // The Reviewer itself failed or was skipped; the run's status already
                // reflects that and there is no verdict to act on.
                state.ReviewApproved = null;
                return iterations;
            }

            var approved = ReviewVerdict.IsApproved(review.Output);
            state.ReviewApproved = approved;

            if (approved || iterations >= _options.MaxReviewIterations)
            {
                if (!approved)
                {
                    _logger.LogWarning(
                        "Run {RunId}: the reviewer still wanted changes after {Iterations} " +
                        "revision rounds. Returning the work unapproved.",
                        state.RunId, iterations);
                }

                return iterations;
            }

            iterations++;

            _logger.LogInformation(
                "Run {RunId}: reviewer asked for changes; starting revision round {Round}.",
                state.RunId, iterations);

            var revisable = reviewerTask.DependsOn
                .Select(id => state.Plan.Tasks.FirstOrDefault(t =>
                    string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)))
                .Where(t => t is not null)
                .Select(t => t!)
                .ToList();

            if (revisable.Count == 0)
            {
                // Nothing upstream to revise, so another round would ask the same
                // question and get the same answer.
                return iterations;
            }

            foreach (var task in revisable)
            {
                if (state.WouldExceedBudget(_options.TotalTokenBudget))
                {
                    state.BudgetExhausted = true;
                    return iterations;
                }

                var feedback = new StringBuilder(state.BuildPreviousResults(task))
                    .AppendLine()
                    .AppendLine("### Reviewer feedback to address")
                    .AppendLine(review.Output)
                    .ToString();

                var execution = await ExecuteWithRetryAsync(
                    state, task, _registry.Get(task.Agent), state.NextOrder(), feedback,
                    cancellationToken);

                state.Record(execution);
            }

            if (state.WouldExceedBudget(_options.TotalTokenBudget))
            {
                state.BudgetExhausted = true;
                return iterations;
            }

            var reviewerAgent = _registry.Get(reviewerTask.Agent);
            var reReview = await ExecuteWithRetryAsync(
                state, reviewerTask, reviewerAgent, state.NextOrder(),
                state.BuildPreviousResults(reviewerTask), cancellationToken);

            state.Record(reReview);
        }
    }

    /// <summary>Mutable bookkeeping for one run.</summary>
    private sealed class RunState
    {
        private int _order;
        private int _inputTokens;
        private int _outputTokens;

        public RunState(Guid runId, string userRequest)
        {
            RunId = runId;
            UserRequest = userRequest;
            Goal = userRequest;
        }

        public Guid RunId { get; }

        public string UserRequest { get; }

        public string Goal { get; set; }

        public TaskPlan? Plan { get; set; }

        public bool? ReviewApproved { get; set; }

        public bool BudgetExhausted { get; set; }

        public IReadOnlyList<StoredMemory>? RecalledMemories { get; set; }

        public ConcurrentDictionary<string, TaskExecution> Executions { get; } = new();

        public int TotalTokens => _inputTokens + _outputTokens;

        /// <summary>
        /// Plan tasks that have reached an outcome. Excludes the planning call, which is
        /// recorded as an execution but is not one of the plan's tasks — counting it
        /// would report progress of 1 before any task had run.
        /// </summary>
        public int FinishedTaskCount =>
            Executions.Keys.Count(id => id != PlanningTaskId);

        public int NextOrder() => Interlocked.Increment(ref _order);

        public void AddTokens(int input, int output)
        {
            Interlocked.Add(ref _inputTokens, input);
            Interlocked.Add(ref _outputTokens, output);
        }

        public bool WouldExceedBudget(int budget) => TotalTokens >= budget;

        /// <summary>
        /// A re-run replaces the earlier execution for that task, so the result reports
        /// the final state of each task rather than one row per attempt.
        /// </summary>
        public void Record(TaskExecution execution) =>
            Executions[execution.TaskId] = execution;

        public bool Succeeded(string taskId) =>
            Executions.TryGetValue(taskId, out var execution)
            && execution.Status == ExecutionStatus.Completed;

        /// <summary>
        /// Concatenates the outputs this task depends on, each labelled with its source.
        /// The agent's prompt declares this section untrusted data.
        /// </summary>
        public string BuildPreviousResults(PlanTask task)
        {
            var builder = new StringBuilder();

            foreach (var dependency in task.DependsOn)
            {
                if (!Executions.TryGetValue(dependency, out var execution)
                    || execution.Status != ExecutionStatus.Completed)
                {
                    continue;
                }

                builder
                    .AppendLine($"### Output of {execution.TaskId} ({execution.Agent})")
                    .AppendLine(execution.Output)
                    .AppendLine();
            }

            return builder.ToString().TrimEnd();
        }

        public RunResult ToResult(
            RunStatus status,
            long durationMs,
            string? failureReason,
            int reviewIterations = 0)
        {
            var ordered = Executions.Values.OrderBy(e => e.Order).ToList();

            return new RunResult(
                RunId: RunId,
                Status: status,
                Goal: Goal,
                FinalOutput: SelectFinalOutput(ordered),
                Executions: ordered,
                InputTokens: _inputTokens,
                OutputTokens: _outputTokens,
                DurationMs: durationMs,
                ReviewIterations: reviewIterations,
                ReviewApproved: ReviewApproved,
                FailureReason: failureReason,
                Plan: Plan);
        }

        /// <summary>
        /// The deliverable is whatever the Writer produced. Failing that, the last
        /// completed task that is not the planner or the reviewer — their output is
        /// about the work, not the work itself.
        /// </summary>
        private static string SelectFinalOutput(IReadOnlyList<TaskExecution> executions)
        {
            var completed = executions
                .Where(e => e.Status == ExecutionStatus.Completed
                            && e.TaskId != PlanningTaskId
                            && e.Agent != AgentNames.Reviewer)
                .ToList();

            var writer = completed.LastOrDefault(e => e.Agent == AgentNames.Writer);

            return writer?.Output
                   ?? completed.LastOrDefault()?.Output
                   ?? string.Empty;
        }
    }
}
