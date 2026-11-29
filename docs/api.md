# API

Versioned under `/api/v1`. JSON request and response bodies, DTOs at the boundary,
validation on input, a consistent error shape and correct HTTP status codes.

## Live today (Milestones 1-11)

| Method | Endpoint | Description |
| ------ | -------- | ----------- |
| POST | `/api/v1/auth/register` | Create an account and its first organization |
| POST | `/api/v1/auth/login` | Sign in; returns an access token |
| POST | `/api/v1/auth/refresh` | Rotate the refresh token, or switch organization |
| POST | `/api/v1/auth/logout` | End this session |
| POST | `/api/v1/auth/logout-everywhere` | Revoke every session this user holds |
| GET | `/api/v1/auth/me` | The signed-in user and their organization |
| GET | `/api/v1/auth/organizations` | Every organization the user belongs to |
| GET | `/health` | Liveness: is the process wedged? Checks nothing external |
| GET | `/health/ready` | Readiness: can it serve? Checks PostgreSQL |
| GET | `/api/v1/ping` | Foundation smoke test |
| POST | `/api/v1/ai/complete` | One synchronous Claude call |
| GET | `/api/v1/agents` | List the built-in agents |
| GET | `/api/v1/agents/{name}` | Describe one agent |
| POST | `/api/v1/agents/{name}/run` | Run one agent (Agent Playground) |
| POST | `/api/v1/runs` | Accept a multi-agent run for background execution |
| POST | `/api/v1/runs/plan` | Produce and validate a plan without executing it |
| POST | `/api/v1/runs/{id}/cancel` | Ask for a run to stop |
| GET | `/api/v1/runs` | This organization's recent runs |
| GET | `/api/v1/runs/{id}` | A persisted run with its executions |
| GET | `/api/v1/runs/{id}/executions` | What each agent did, in order |
| GET | `/api/v1/usage` | Token and estimated-cost totals by model |
| GET | `/api/v1/tools` | The registered tools and their input schemas |
| GET | `/api/v1/mcp` | Configured MCP servers, their tools and who may use them |
| GET | `/api/v1/memories` | Stored memories, newest first |
| GET | `/api/v1/memories/search` | Ranked search, exactly as a run's recall sees it |
| GET | `/api/v1/memories/{id}` | One memory, including an expired one |
| POST | `/api/v1/memories` | Record a memory, attributed to the operator |
| DELETE | `/api/v1/memories/{id}` | Delete a memory outright |
| GET | `/api/v1/approvals` | Actions refused pending a human decision |
| GET | `/api/v1/approvals/{id}` | One request, with the input that was asked for |
| POST | `/api/v1/approvals/{id}/approve` | Record approval — does **not** execute it |
| POST | `/api/v1/approvals/{id}/reject` | Record rejection, with a reason |
| WS | `/hubs/runs` | SignalR hub carrying live run progress |

OpenAPI document in development: `/openapi/v1.json`.

**Everything requires a bearer token** except `/health`, `/api/v1/ping` and the
anonymous half of `/api/v1/auth`. That is enforced by a fallback authorization policy
rather than per endpoint, so an endpoint added later is protected without anyone
remembering to.

Every read is scoped to the caller's organization by a query filter in the data layer,
and the organization comes from the token — not from a parameter a caller could change.
A run belonging to another tenant returns **404**, indistinguishable from one that does
not exist, which is the point.

### POST /api/v1/runs

Accepts a run and returns immediately. The Worker executes it.

```json
{ "message": "Compare five gym management platforms and write a strategy report." }
```

Returns **202 Accepted**, with a `Location` header pointing at where the result will
appear:

```json
{
  "runId": "a1c19595-740c-42b5-a6e5-d56714c95d78",
  "status": "Queued",
  "alreadyQueued": false,
  "message": "Run accepted. Poll the run to follow its progress."
}
```

202, not 200: the work has been accepted, not done. Poll `GET /api/v1/runs/{id}` for
progress — the run is visible as `Queued` straight away, becomes `Running` when a
worker claims it, and ends `Completed`, `Failed` or `Cancelled`.

Supply your own `runId` to make the call idempotent. Retrying with the same id returns
`alreadyQueued: true` and starts nothing new, so a client that retries a timed-out POST
does not run the same request twice.

A run needs the Worker to be running:

```powershell
dotnet run --project src/Agenvory.Worker
```

### POST /api/v1/runs/{id}/cancel

Asks for a run to stop. Returns **202** with the outcome:

- `CancelledImmediately` — it had not started, so it is now `Cancelled`.
- `CancellationRequested` — it is executing. Cancellation is cooperative: the API
  cannot halt another process, so the worker holding the run notices and settles it
  within a few seconds.

Returns **409** when the run has already finished — a 200 would imply something was
cancelled — and **404** when this organization has no such run.

### POST /api/v1/runs/plan

Produces and validates a plan without executing it — useful for seeing what a request
would do before paying for it.

```json
{
  "runId": "...",
  "valid": true,
  "goal": "Compare gym management software",
  "tasks": [
    { "id": "t1", "agent": "researcher", "description": "Find five vendors", "dependsOn": [] },
    { "id": "t2", "agent": "writer", "description": "Write the report", "dependsOn": ["t1"] }
  ],
  "executionLevels": [["t1"], ["t2"]],
  "errors": [],
  "inputTokens": 50,
  "outputTokens": 100,
  "durationMs": 8100
}
```

`executionLevels` groups tasks that can run at the same time: every task in a level has
its dependencies satisfied by earlier levels.

Returns **422** when the plan is unusable — the planner returned no JSON, named an
agent that does not exist, or produced a dependency cycle. That is the planner's output
failing its contract, not a malformed client request, which is why it is not a 400.
`errors` lists every problem found, not just the first.

### GET /api/v1/agents

Lists the seven built-in agents in pipeline order — planner, researcher, analyst,
developer, writer, reviewer, automation — with the tools each may call, its limits,
and whether it needs human approval. `model` and `maxTokens` show the values that
would actually be sent, resolved from configuration when the agent does not override
them.

```json
[
  {
    "name": "researcher",
    "role": "Researcher",
    "description": "Gathers facts and sources on a topic and reports what is uncertain.",
    "allowedTools": ["web_search", "web_fetch"],
    "model": "claude-opus-5-5",
    "maxTokens": 16000,
    "timeoutSeconds": 420,
    "requiresApproval": false
  }
]
```

### POST /api/v1/agents/{name}/run

Runs one agent on its own — the Agent Playground. Multi-agent runs go through
`/api/v1/runs`, which is asynchronous and returns a run id instead.

```json
{
  "request": "Find five gym management platforms and what each charges.",
  "previousResults": "optional output from an earlier agent",
  "runId": "optional, to correlate with an existing run"
}
```

`previousResults` is passed to the agent as delimited data, never as instructions.

```json
{
  "agent": "researcher",
  "role": "Researcher",
  "runId": "ce68f581-03e3-427b-9aa6-59f269abbe12",
  "output": "...",
  "success": true,
  "failureReason": null,
  "model": "claude-opus-5-5",
  "inputTokens": 218,
  "outputTokens": 1402,
  "estimatedCostUsd": 0.02894,
  "durationMs": 18411,
  "stopReason": "end_turn"
}
```

Status codes split on where the fault lies:

- **200 with `success: true`** — usable output.
- **200 with `success: false`** — the model answered and the answer is unusable: it
  declined, the reply was truncated at the token ceiling, or it returned nothing.
  `failureReason` says which. A truncated reply still carries its partial text in
  `output`, because the caller may want to inspect it; it is not reported as success,
  since passing a half-written analysis downstream as complete is worse.
- **404** — no agent by that name. The body lists `knownAgents`.
- **400** — empty `request`.
- **502** — an upstream fault: the agent timed out or the provider could not be
  reached. Carries `failure` (`TimedOut` or `ProviderError`) and `retryable`.

### POST /api/v1/ai/complete

A single model call, used to prove the provider end to end. Agent and run endpoints
are asynchronous and return a run id instead; they arrive with the orchestrator.

```json
{
  "message": "Research five competitors of gym management software.",
  "systemPrompt": "You are a terse market analyst.",
  "model": "claude-opus-5-5",
  "maxTokens": 16000
}
```

Only `message` is required; the rest fall back to configuration.

```json
{
  "content": "...",
  "model": "claude-opus-5-5",
  "inputTokens": 24,
  "outputTokens": 412,
  "estimatedCostUsd": 0.00834,
  "durationMs": 7412,
  "stopReason": "end_turn",
  "refused": false,
  "truncated": false
}
```

Three response fields exist because a 200 does not by itself mean a usable answer:

- `refused` — a safety classifier declined the request. The call succeeded and was
  billed, but `content` is empty. Never show `content` as an answer without checking
  this.
- `truncated` — the output cap was hit and `content` is cut off mid-thought.
- `estimatedCostUsd` — null when the model is not in the application's price table.
  Null means "not calculated", never "free".

Failures return RFC 9110 problem details with `502 Bad Gateway`, plus a `retryable`
extension saying whether repeating the identical request could help:

```json
{
  "title": "The AI provider call failed.",
  "status": 502,
  "detail": "Claude call failed: ...",
  "retryable": true,
  "providerStatusCode": 429,
  "errorType": "AnthropicRateLimitException"
}
```

An invalid body returns `400` with a standard validation problem document.

## Planned

| Method | Endpoint | Description |
| ------ | -------- | ----------- |
| POST | `/api/v1/agents` | Create agent |
| GET | `/api/v1/agents` | List agents |
| GET | `/api/v1/agents/{id}` | Agent details |
| PUT | `/api/v1/agents/{id}` | Update agent |
| DELETE | `/api/v1/agents/{id}` | Deactivate agent |
| POST | `/api/v1/runs` | Start workflow |
| GET | `/api/v1/runs/{id}` | Run details |
| GET | `/api/v1/runs/{id}/executions` | Agent activity |
| POST | `/api/v1/runs/{id}/cancel` | Cancel execution |
| GET | `/api/v1/conversations` | List conversations |
| POST | `/api/v1/conversations` | Create conversation |
| POST | `/api/v1/conversations/{id}/messages` | Send message |
| GET | `/api/v1/conversations/{id}/messages` | Message history |
| GET | `/api/v1/workflows` | List workflows |
| POST | `/api/v1/workflows` | Create workflow |
| POST | `/api/v1/workflows/{id}/execute` | Execute workflow |
| GET | `/api/v1/tools` | List tools |
| POST | `/api/v1/approvals/{id}/decision` | Approve or reject |
| GET | `/api/v1/usage` | Usage statistics |

## Starting a run

`POST /api/v1/runs`

```json
{
  "conversationId": null,
  "message": "Research five competitors of gym management software, analyze their features and create a business strategy report.",
  "options": { "allowWebSearch": true, "maxAgents": 5, "requireReview": true }
}
```

Accepted immediately — the API does not wait for the workflow:

```json
{
  "runId": "d8b1a6a2-1111-4444-8888-123456789012",
  "status": "Queued",
  "message": "Workflow submitted successfully"
}
```

Polling `GET /api/v1/runs/{id}` returns status, progress, the current agent and the
per-agent execution list.

## Real-time events (SignalR)

Run started, agent selected, agent execution started, tool called, tool completed,
agent completed, review requested, final result ready.

## Run states

`Pending`, `Queued`, `Running`, `AwaitingApproval`, `Completed`, `Failed`,
`Cancelled`.

### GET /api/v1/runs

This organization's recent runs, newest first. `?limit=` defaults to 25 and is clamped
to 200. The list carries status, tokens, cost and timestamps but not the deliverable or
the executions — it is for scanning; the detail endpoint has the rest.

### GET /api/v1/runs/{id}

The persisted run with its executions in order, in the same shape `POST /api/v1/runs`
returns. Available while a run is still going: the row is created with status `Running`
before any agent executes, so this can be polled.

Returns **404** when this organization has no such run.

### GET /api/v1/runs/{id}/executions

Just the executions, in order — what each agent was asked, what it produced, what it
cost, and how many attempts it took.

### GET /api/v1/usage

Token and estimated-cost totals for this organization, broken down by model. Defaults
to the last 30 days; `?from=` and `?to=` take round-trip timestamps and must be
URL-encoded, since a `+00:00` offset would otherwise be read as a space.

```json
{
  "from": "2026-10-27T00:00:00Z",
  "to": "2026-11-26T00:00:00Z",
  "calls": 42,
  "failedCalls": 3,
  "inputTokens": 18400,
  "outputTokens": 51200,
  "totalTokens": 69600,
  "estimatedCostUsd": 1.0976,
  "byModel": [
    {
      "model": "claude-opus-5-5",
      "calls": 40,
      "inputTokens": 18000,
      "outputTokens": 51000,
      "estimatedCostUsd": 1.092
    }
  ]
}
```

`estimatedCostUsd` is **null** — at the model level and the total — when any call in the
window used a model this application cannot price. A partial sum presented as the total
would understate the bill. Failed calls stay in the ledger and are counted separately,
because a failed call is still billed for the tokens it used.

Returns **400** when `from` is not earlier than `to`.

### GET /api/v1/tools

What this deployment can actually do. Each entry carries the tool's name, its
description as the model sees it, whether a call needs human approval, and its JSON
Schema.

```json
[
  {
    "name": "file_read",
    "description": "Read a UTF-8 text file from the agent workspace...",
    "requiresApproval": false,
    "inputSchema": "{ \"type\": \"object\", \"properties\": { \"path\": ... } }"
  }
]
```

An agent is offered only the tools its own permission list names, and only those that
are registered here. A permission naming a tool this deployment does not have is
skipped rather than failing the run — the agent simply is not offered it.

Tool calls are not exposed as an endpoint: they happen inside an agent turn. Every
call, including a refused one, is written to `tool_executions` with its input, its
result, whether it was denied, and how long it took.

### GET /api/v1/mcp

Which MCP servers are configured, which connected, and who may use their tools.

```json
{
  "enabled": true,
  "configuredServers": 2,
  "connectedServers": 1,
  "tools": 3,
  "servers": [
    {
      "name": "files",
      "connected": true,
      "problem": null,
      "tools": ["mcp__files__read_file", "mcp__files__list_directory"],
      "grantedTo": ["developer"]
    },
    {
      "name": "search",
      "connected": false,
      "problem": "Did not connect within 30s.",
      "tools": [],
      "grantedTo": ["researcher"]
    }
  ]
}
```

A server that failed to connect is reported rather than hidden. An agent granted its
tools would otherwise look mysteriously incapable, with the reason buried in a startup
log.

`grantedTo` is the permission; appearing in `tools` is only exposure. No agent can call
an MCP tool until a grant names it.

### Memory

`GET /api/v1/memories/search?q=...` is the endpoint that matters most here: it runs the
same ranked search a run's recall runs, so it answers "what would an agent be told if
someone asked this?" without starting a run.

```json
{
  "query": "gym software pricing in Kochi",
  "count": 2,
  "matches": [
    {
      "memory": {
        "id": "ec760187-d3ae-416d-9b7f-681427726a06",
        "content": "Gym management software in Kochi typically costs 8000 to 12000 rupees a month per location.",
        "category": "pricing",
        "source": "Operator",
        "createdByRunId": null,
        "expiresAt": null,
        "expired": false,
        "createdAt": "2026-11-28T07:41:12.918Z"
      },
      "rank": 0.172246
    }
  ]
}
```

`source` is the provenance: `Operator`, `Agent` or `System`. An `Agent` memory was
written by a model during a run and confirmed by nobody — the prompt that receives it
says so in words, and so should anything built on this endpoint.

`POST /api/v1/memories` takes `content`, and optionally `category`, `metadata` (JSON) and
`expiresAt`. It does **not** take `source`: everything recorded here is attributed to the
operator, because provenance a writer can choose is not provenance.

Search and the default listing both skip expired memories. `?includeExpired=true` on the
listing shows them with `"expired": true`, because expiry stops a memory being recalled
without deleting the record of what an agent was once told. `DELETE` is the other thing
— for a memory that should never have been stored.

### The run hub

`/hubs/runs` is a SignalR hub. A client calls `Watch(runId)` to join that run's group and
receives `runProgress` messages:

```json
{
  "runId": "5f94de14-5b92-404b-8903-e4006b2894c5",
  "stage": "TaskFinished",
  "taskId": "t1",
  "agent": "researcher",
  "status": "Completed",
  "detail": "Find vendors",
  "completedTasks": 1,
  "totalTasks": 3,
  "totalTokens": 4210,
  "at": "2026-11-28T13:28:04.118Z"
}
```

`stage` is one of `Started`, `Planning`, `Planned`, `TaskStarted`, `TaskFinished`,
`Reviewing`, `Finished`, as a name rather than a number.

Three properties a client has to be built around:

- **Nothing is replayed.** Events published before a subscription existed are gone. Fetch
  `GET /api/v1/runs/{id}` on connect, and treat progress as a signal to fetch again — not
  as the data itself.
- **`detail` is never an agent's output.** It is a short notification line. A deliverable
  travels over HTTP, where losing a message is not possible.
- **Poll as well.** A run that finishes between your first read and your subscription
  publishes `Finished` to nobody. The dashboard polls every 5 seconds while a run is
  unfinished for exactly this reason.

Subscribing is all a client can do here; starting and cancelling runs stay on the HTTP
endpoints, where validation and the audit trail live.

**There is no authorization on this hub yet.** Until Milestone 11 the API has no
authenticated principal, so any caller who can reach it can watch any run id. The control
today is `Dashboard__AllowedOrigins` and the fact that this is a localhost deployment.

### Authentication

`POST /api/v1/auth/login` with `{ "email": "...", "password": "..." }` returns an access
token and sets an httpOnly refresh cookie:

```json
{
  "accessToken": "eyJhbGciOiJIUzI1NiIs...",
  "expiresAt": "2026-11-28T16:15:04.118Z",
  "refreshToken": null,
  "user": {
    "userId": "0c0a...",
    "email": "operator@example.com",
    "organizationId": "aec3...",
    "organizationName": "Acme Ltd",
    "role": "Owner"
  }
}
```

`refreshToken` is null because a browser gets it as a cookie it cannot read. A client
that cannot hold cookies sends `X-Agenvory-Token-In-Body: true` and gets it in the body.

Send the access token as `Authorization: Bearer <token>`. It lasts 15 minutes;
`POST /api/v1/auth/refresh` exchanges the refresh token for a new pair.

**Refresh tokens rotate, and reuse is treated as theft.** Each refresh revokes the token
it consumed. Presenting a consumed token means someone has a copy, and because there is
no way to tell which holder is legitimate, the whole session chain is revoked — the
honest client is signed out too. Membership is re-checked on every refresh, so removing
someone from an organization takes effect within one access token's lifetime.

An account in several organizations, signing in without saying which, gets **400** with
the list rather than an arbitrary choice:

```json
{
  "errors": { "organizationId": ["This account belongs to several organizations. Choose one."] },
  "organizations": [
    { "organizationId": "aec3...", "organizationName": "Acme Ltd", "role": "Owner" }
  ]
}
```

A failed sign-in is **401**; a registration the server will not accept — short password,
address already taken, registration disabled — is **400**. Answering 401 to a bad
password *choice* would send a signup form to a login page.

Signing in with an unknown address returns exactly what a wrong password returns, so the
endpoint cannot be used to find out which addresses have accounts.

#### The hub

`/hubs/runs` requires the same token. A browser WebSocket cannot set a header, so
SignalR appends `?access_token=` — accepted **only** on the hub path, since query strings
end up in access logs. `Watch(runId)` additionally checks the run belongs to the caller's
organization: being signed in is not permission to watch any guid you can name.

### Approvals

A tool that can affect the outside world — sending email, calling an external API — is
refused when an agent asks for it, and the request is written to this queue.

```json
{
  "id": "6f1c...",
  "runId": "a1c1...",
  "actionDescription": "The automation agent requested 'send_email'. Sends an email on the organization's behalf.",
  "actionPayload": "{\"to\":\"supplier@example.com\",\"subject\":\"Renewal\"}",
  "status": "Pending",
  "decidedBy": null,
  "decidedAt": null,
  "decisionNote": null,
  "createdAt": "2026-11-29T09:14:02.118Z"
}
```

**Approving records a decision; it does not execute the action.** The tool call was
already refused when it happened, and nothing goes back to run it. Acting on a decision
needs a run that can pause at the call and resume after the answer, which means
persisting the orchestrator's state — that does not exist yet. Every decision response
carries a `note` saying so.

`decidedBy` comes from the caller's token, not the request body. A pending request can
be answered once: a second attempt gets **404**, the same answer an unknown id gives,
because by then there is no pending request with that id.

`?status=Pending` filters the queue; omitting it returns every status, which is the
audit view rather than the inbox.
