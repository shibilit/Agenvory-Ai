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
 * The current access token, or null when nobody is signed in.
 *
 * A module variable, deliberately: not localStorage, not a cookie script can read.
 * A cross-site scripting bug then gets a credential that expires in minutes rather than
 * the long-lived refresh token, which the browser keeps httpOnly. The cost is that a
 * page reload loses it, which is why the app asks /auth/refresh on mount.
 */
let accessToken: string | null = null;

export function setAccessToken(token: string | null) {
  accessToken = token;
}

export function getAccessToken() {
  return accessToken;
}

/**
 * Called when the API rejects a token the client believed was good.
 *
 * Set by the auth provider. Without it a stale session would leave every page showing
 * the same 401 error instead of a login form.
 */
let onUnauthorized: (() => void) | null = null;

export function setUnauthorizedHandler(handler: (() => void) | null) {
  onUnauthorized = handler;
}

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
        ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}),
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

  if (response.status === 401) {
    // The token was rejected: expired beyond the renewal window, or revoked. Tell the
    // provider so the app shows a login form rather than this error on every page.
    onUnauthorized?.();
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
