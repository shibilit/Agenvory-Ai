# Architecture

## Runtime shape

```
Next.js frontend  ->  ASP.NET Core API  ->  Application layer  ->  Domain layer
                                        \-> Infrastructure layer -> PostgreSQL
                                                                 -> Claude API
                                                                 -> MCP tools
                          Background Worker (durable execution)
```

The API accepts a request, writes the run as `Queued` and returns its id. It never
blocks on a long-running agent workflow. The Worker claims queued runs and executes
them. The queue is the `agent_runs` table itself — the run row is the job, so claiming
work and recording its result happen in one transaction against one row. Progress
reaches the browser over SignalR (Milestone 10); until then, poll the run.

## Projects

| Project | Responsibility |
| ------- | -------------- |
| Agenvory.API | REST endpoints, authentication, SignalR hubs |
| Agenvory.Application | Agent interfaces, orchestration, use cases |
| Agenvory.Domain | Entities, enums, value objects, domain events |
| Agenvory.Infrastructure | Claude, PostgreSQL, MCP, external services |
| Agenvory.Worker | Background execution of queued runs |
| Agenvory.UnitTests | Domain and application unit tests |
| Agenvory.IntegrationTests | API and database integration tests |

## Dependency rule

Dependencies point inward. Domain has no project references. Application references
only Domain and declares interfaces. Infrastructure implements those interfaces.
API and Worker are composition roots: they wire concrete implementations into DI.

A vendor type — an Anthropic SDK model, an `NpgsqlConnection`, an MCP client — must
not appear in a signature above the Infrastructure layer.

## Execution flow of one run

1. User sends a natural-language request.
2. The Planner produces a JSON task plan: tasks with `id`, `agent`, `description`,
   `dependsOn`.
3. `TaskPlanParser` extracts the object; `TaskPlanValidator` decides whether it may run
   — known agents, no planner self-assignment, unique ids, resolvable dependencies, no
   cycles, within `MaxTasks`.
4. `TaskPlanScheduler` groups the plan into levels. Tasks in a level have all their
   dependencies satisfied by earlier levels, so they run in parallel up to
   `MaxParallelTasks`.
5. Each task receives its dependencies' outputs as delimited, untrusted data. A
   retryable failure is retried up to `MaxRetriesPerTask`; a refusal is not.
6. An agent with tool permissions may enter a tool-use loop. Every call goes through
   `ToolExecutor` — permission against the agent's own list, registration, approval,
   JSON Schema validation, execution, audit record — bounded by `MaxToolCallsPerTurn`
   and, per call, by `ToolTimeoutSeconds`, which the executor enforces itself rather
   than trusting a tool to observe its cancellation token.
7. The Reviewer inspects the deliverable. On REVISE, the tasks it depends on are re-run
   with its findings attached and reviewed again, up to `MaxReviewIterations`.
8. The run returns the deliverable, every execution, token counts and the review
   verdict, persisted to `agent_runs`, `agent_executions`, `tool_executions` and
   `usage_records`.

Steps 2 to 8 happen in the Worker, not in the request that accepted the run. A claim is
a timestamp rather than a lock, so a worker that dies leaves a run that the reaper
returns to the queue once the lease expires — bounded by `MaxAttempts`, because a run
that kills its worker every time must not be retried forever.

## Limits

Every loop in this system is bounded, and the bound is configuration rather than a
constant in code:

| Limit | Stops |
| ----- | ----- |
| `MaxTasks` | An oversized plan. Rejected, not trimmed. |
| `MaxParallelTasks` | One run exhausting the API rate limit by itself. |
| `MaxRetriesPerTask` | A failing task retrying without end. |
| `MaxReviewIterations` | A Reviewer that never approves. |
| `TotalTokenBudget` | Runaway spend. Checked before each task starts. |
| `RunTimeoutSeconds` | A run that never finishes. |
| Per-agent `TimeoutSeconds` | One agent turn hanging the run. |
| `Worker:LeaseSeconds` | A run stuck Running forever because its worker died. |
| `Worker:MaxAttempts` | A run that crashes its worker being retried without end. |
| `MaxToolCallsPerTurn` | A model that keeps asking for one more tool call. |
| `ToolTimeoutSeconds` | A tool that never returns, cooperative or not. |
| `MaxOutputCharacters` | A tool result eating the context window and the budget. |

Cancellation is cooperative through `CancellationToken` and propagates from the caller
down to the model call. A run's own timeout, by contrast, becomes a failed result — the
caller gets the partial executions rather than an exception.
