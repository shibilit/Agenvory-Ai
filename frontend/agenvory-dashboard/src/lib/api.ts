import type {
  Agent,
  CancelResult,
  McpStatus,
  Memory,
  MemorySearchResult,
  Plan,
  Run,
  RunAccepted,
  RunSummary,
  Tool,
  Usage,
} from "./types";

/**
 * Where the API lives. Read at module load, because it is a build-time public variable
 * and Next inlines it — reading it per call would not make it any more dynamic.
 */
export const API_BASE_URL =
  process.env.NEXT_PUBLIC_API_BASE_URL?.replace(/\/$/, "") ?? "http://localhost:5080";

/**
 * A failed request, carrying what the API actually said.
 *
 * The API returns ProblemDetails, so there is usually a `title` and a `detail` worth
 * showing. A bare "Request failed" would throw away the one useful thing in the
 * response — and the common failure here is a validation problem whose message names
 * the field.
 */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly problem?: unknown,
  ) {
    super(message);
    this.name = "ApiError";
  }

  /** True when the API could not be reached at all, rather than refusing. */
  get isUnreachable() {
    return this.status === 0;
  }
}

interface ProblemDetails {
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
}

function describe(status: number, body: unknown): string {
  if (typeof body === "string" && body.trim().length > 0) {
    return body;
  }

  const problem = body as ProblemDetails | null;

  if (problem?.errors) {
    // Validation problems carry the useful text one level down, per field.
    const messages = Object.entries(problem.errors)
      .flatMap(([field, errors]) => errors.map((error) => `${field}: ${error}`))
      .join("; ");

    if (messages.length > 0) {
      return messages;
    }
  }

  return problem?.detail ?? problem?.title ?? `The API returned ${status}.`;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response;

  try {
    response = await fetch(`${API_BASE_URL}${path}`, {
      ...init,
      headers: {
        ...(init?.body ? { "Content-Type": "application/json" } : {}),
        ...init?.headers,
      },
      // No caching anywhere in this client. Every one of these reads is a live
      // operational figure — a run's status, a token total — and a stale one shown as
      // current is worse than a spinner.
      cache: "no-store",
    });
  } catch (cause) {
    // fetch rejects for a network failure, a CORS refusal and a DNS miss alike, and the
    // browser deliberately does not say which. The API simply being down is much the
    // likeliest, so that is what the message says, with the rest as a hint.
    throw new ApiError(
      0,
      `Could not reach the API at ${API_BASE_URL}. Is it running, and is this origin allowed by Dashboard__AllowedOrigins?`,
      cause,
    );
  }

  if (response.status === 204) {
    return undefined as T;
  }

  const text = await response.text();
  let body: unknown = text;

  if (text.length > 0) {
    try {
      body = JSON.parse(text);
    } catch {
      // Left as text; `describe` handles both.
    }
  }

  if (!response.ok) {
    throw new ApiError(response.status, describe(response.status, body), body);
  }

  return body as T;
}

const json = (body: unknown): RequestInit => ({
  method: "POST",
  body: JSON.stringify(body),
});

export const api = {
  health: () => request<string>("/health"),

  // ---- runs ----------------------------------------------------------------

  listRuns: (limit = 25) => request<RunSummary[]>(`/api/v1/runs?limit=${limit}`),

  getRun: (id: string) => request<Run>(`/api/v1/runs/${id}`),

  /**
   * Accepts a run and returns its id. The run has not executed yet — the Worker picks
   * it up, so a dashboard that reported "done" here would be wrong by minutes.
   */
  startRun: (message: string, runId?: string) =>
    request<RunAccepted>("/api/v1/runs", json({ message, runId })),

  cancelRun: (id: string) =>
    request<CancelResult>(`/api/v1/runs/${id}/cancel`, { method: "POST" }),

  planRun: (message: string) => request<Plan>("/api/v1/runs/plan", json({ message })),

  // ---- capabilities --------------------------------------------------------

  listAgents: () => request<Agent[]>("/api/v1/agents"),

  listTools: () => request<Tool[]>("/api/v1/tools"),

  mcpStatus: () => request<McpStatus>("/api/v1/mcp"),

  // ---- memory --------------------------------------------------------------

  listMemories: (options?: { category?: string; includeExpired?: boolean }) => {
    const query = new URLSearchParams({ limit: "100" });

    if (options?.category) {
      query.set("category", options.category);
    }

    if (options?.includeExpired) {
      query.set("includeExpired", "true");
    }

    return request<Memory[]>(`/api/v1/memories?${query}`);
  },

  searchMemories: (query: string, category?: string) => {
    const params = new URLSearchParams({ q: query });

    if (category) {
      params.set("category", category);
    }

    return request<MemorySearchResult>(`/api/v1/memories/search?${params}`);
  },

  createMemory: (body: {
    content: string;
    category?: string;
    expiresAt?: string;
  }) => request<Memory>("/api/v1/memories", json(body)),

  deleteMemory: (id: string) =>
    request<void>(`/api/v1/memories/${id}`, { method: "DELETE" }),

  // ---- usage ---------------------------------------------------------------

  usage: () => request<Usage>("/api/v1/usage"),
};
