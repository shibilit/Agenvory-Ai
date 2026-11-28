/**
 * The API's response shapes, hand-written to match the records in
 * `src/Agenvory.API/Contracts/`.
 *
 * Hand-written rather than generated from `/openapi/v1.json`: a generator would have to
 * run before every build and its output would be a second thing to review, for a surface
 * of about a dozen types that changes once per milestone. The trade is that these can
 * drift, so `lib/api.ts` validates nothing and types everything — a shape mismatch shows
 * up as `undefined` in the UI rather than as a thrown error, which is why the views
 * render defensively.
 *
 * Statuses are unions of the C# enum names, which is how the API serializes them.
 */

export type RunStatus =
  | "Pending"
  | "Queued"
  | "Running"
  | "AwaitingApproval"
  | "Completed"
  | "Failed"
  | "Cancelled";

export type ExecutionStatus =
  | "Pending"
  | "Running"
  | "Completed"
  | "Failed"
  | "Skipped"
  | "Cancelled";

export type MemorySource = "Operator" | "Agent" | "System";

/** The points a run reports on. Mirrors `RunStage`. */
export type RunStage =
  | "Started"
  | "Planning"
  | "Planned"
  | "TaskStarted"
  | "TaskFinished"
  | "Reviewing"
  | "Finished";

/** One progress event, as it arrives over the hub. Mirrors `RunProgress`. */
export interface RunProgress {
  runId: string;
  stage: RunStage;
  taskId?: string | null;
  agent?: string | null;
  status?: string | null;
  detail?: string | null;
  completedTasks?: number | null;
  totalTasks?: number | null;
  totalTokens: number;
  at?: string | null;
}

export interface RunSummary {
  runId: string;
  status: RunStatus;
  goal: string | null;
  userInput: string;
  reviewApproved: boolean | null;
  inputTokens: number;
  outputTokens: number;
  estimatedCostUsd: number | null;
  durationMs: number;
  createdAt: string;
  completedAt: string | null;
}

export interface Execution {
  order: number;
  taskId: string;
  agent: string;
  description: string;
  status: ExecutionStatus;
  output: string;
  failureReason: string | null;
  inputTokens: number;
  outputTokens: number;
  model: string | null;
  durationMs: number;
  attempts: number;
}

export interface Run {
  runId: string;
  status: RunStatus;
  goal: string;
  finalOutput: string;
  /** Null when the plan had no reviewer step; false when it never passed review. */
  reviewApproved: boolean | null;
  reviewIterations: number;
  failureReason: string | null;
  inputTokens: number;
  outputTokens: number;
  estimatedCostUsd: number | null;
  durationMs: number;
  executions: Execution[];
}

export interface RunAccepted {
  runId: string;
  status: RunStatus;
  /** True when this id was already queued, so nothing new was accepted. */
  alreadyQueued: boolean;
  message: string;
}

export interface CancelResult {
  runId: string;
  outcome: string;
  message: string;
}

export interface PlanTask {
  id: string;
  agent: string;
  description: string;
  dependsOn: string[];
}

export interface Plan {
  runId: string;
  valid: boolean;
  goal: string | null;
  tasks: PlanTask[];
  /** Tasks in the same level run in parallel. */
  executionLevels: string[][];
  errors: string[];
  inputTokens: number;
  outputTokens: number;
  estimatedCostUsd: number | null;
  durationMs: number;
}

export interface Agent {
  name: string;
  role: string;
  description: string;
  /** The *effective* list, resolved through the tool policy — not what the agent declares. */
  allowedTools: string[];
  model: string;
  maxTokens: number;
  timeoutSeconds: number;
  requiresApproval: boolean;
}

export interface Tool {
  name: string;
  description: string;
  requiresApproval: boolean;
  inputSchema: string;
}

export interface McpServer {
  name: string;
  connected: boolean;
  problem: string | null;
  tools: string[];
  grantedTo: string[];
}

export interface McpStatus {
  enabled: boolean;
  configuredServers: number;
  connectedServers: number;
  tools: number;
  servers: McpServer[];
}

export interface Memory {
  id: string;
  content: string;
  category: string | null;
  metadata: string | null;
  source: MemorySource;
  createdByRunId: string | null;
  expiresAt: string | null;
  expired: boolean;
  createdAt: string;
}

export interface MemoryMatch {
  memory: Memory;
  /** The ts_rank score. Zero when the search had no terms and recents were returned. */
  rank: number;
}

export interface MemorySearchResult {
  query: string;
  count: number;
  matches: MemoryMatch[];
}

export interface ModelUsage {
  model: string;
  calls: number;
  inputTokens: number;
  outputTokens: number;
  estimatedCostUsd: number | null;
}

export interface Usage {
  from: string;
  to: string;
  calls: number;
  failedCalls: number;
  inputTokens: number;
  outputTokens: number;
  totalTokens: number;
  /** Null when any call used a model the API cannot price. Never render it as 0. */
  estimatedCostUsd: number | null;
  byModel: ModelUsage[];
}
