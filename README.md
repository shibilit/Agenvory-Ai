# Agenvory AI

Multi-agent AI orchestration platform. Specialized Claude-backed agents collaborate
under a central orchestrator to research, analyze, write and execute business
workflows.

`Agenvory` is a working name, not a cleared trademark.

## Requirements

- .NET 10 SDK
- Node.js 20 or newer (for the dashboard)
- Docker Desktop (for local PostgreSQL)
- An Anthropic API key (from Milestone 2 on)

## Getting started

```powershell
Copy-Item .env.example .env
```

```powershell
dotnet build
```

```powershell
dotnet test
```

```powershell
dotnet run --project src/Agenvory.API
```

The API listens on `http://localhost:5080`. Check `GET /health` and
`GET /api/v1/ping`.

Local database:

```powershell
docker compose up -d postgres
```

## Layout

```
src/Agenvory.Domain            entities, enums - no outward dependencies
src/Agenvory.Application       agent contracts, orchestration, use cases
src/Agenvory.Infrastructure    Claude, PostgreSQL, MCP, external services
src/Agenvory.API               REST API, SignalR
src/Agenvory.Worker            background execution
src/Agenvory.UnitTests         domain and application tests
src/Agenvory.IntegrationTests  API and database tests
frontend/agenvory-dashboard    Next.js operator console
docs/                          architecture, database, API
```

## Documentation

- [Architecture](docs/architecture.md)
- [Database](docs/database.md)
- [API](docs/api.md)
- [CONTRIBUTING.md](CONTRIBUTING.md) — branching, CI and what to run before a PR
- [CLAUDE.md](CLAUDE.md) — project instructions and milestone tracker

## Trying the Claude integration

Put a signing key in `.env` as `Auth__SigningKey` — the API will not start without one,
by design, since it cannot issue a token otherwise. Add your Anthropic key as
`Claude__ApiKey` when you want agents to actually run. Then:

```powershell
dotnet run --project src/Agenvory.API
```

```powershell
curl -X POST http://localhost:5080/api/v1/ai/complete -H "Content-Type: application/json" -d '{\"message\":\"Say hello in five words.\"}'
```

The reply carries the content, the model that served it, token counts, an estimated
cost, and flags for a refusal or a truncated answer.

**The key is optional to start.** Without one the API still boots and everything that
does not call the model works — signing in, the dashboard, memory, the tool catalogue,
run history. A call that does need the model fails with a message naming the missing
setting, and both the API and the Worker say so once at startup. Requiring it to boot
used to be the behaviour, and it meant nobody could even sign up without an Anthropic
account.

## The agents

Seven specialized agents, listed at `GET /api/v1/agents`:

| Agent | Does | May call |
| ----- | ---- | -------- |
| planner | Breaks a request into a dependency-ordered task plan | — |
| researcher | Gathers facts and reports what is uncertain | web search, web fetch, memory search |
| analyst | Compares options and quantifies trade-offs | database (read-only), memory search and write |
| developer | Writes and reviews code in a controlled workspace | sandboxed file read/write |
| writer | Produces the finished report or proposal | — |
| reviewer | Checks the deliverable and returns a verdict | — |
| automation | Plans calls to approved external APIs | HTTP, email — approval required |

Run one on its own:

```powershell
curl -X POST http://localhost:5080/api/v1/agents/researcher/run -H "Content-Type: application/json" -d '{\"request\":\"Find five gym management platforms.\"}'
```

## Running the whole team

Runs execute in the background, so you need both processes:

```powershell
dotnet run --project src/Agenvory.API
```

```powershell
dotnet run --project src/Agenvory.Worker
```

Accept a run — this returns straight away with its id:

```powershell
curl -X POST http://localhost:5080/api/v1/runs -H "Content-Type: application/json" -d '{\"message\":\"Compare five gym management platforms and write a strategy report.\"}'
```

Then follow it:

```powershell
curl http://localhost:5080/api/v1/runs/<runId>
```

The Planner breaks the request into tasks, the orchestrator validates the plan and runs
it in dependency order (independent tasks in parallel), and the Reviewer checks the
result. The run is visible as `Queued` immediately, `Running` once a worker claims it,
and finally carries the deliverable, every agent execution, token counts and an
estimated cost.

Supply your own `runId` to make the call idempotent — retrying will not start a second
run. Change your mind with `POST /api/v1/runs/{id}/cancel`.

To see the plan without paying for the run:

```powershell
curl -X POST http://localhost:5080/api/v1/runs/plan -H "Content-Type: application/json" -d '{\"message\":\"Compare five gym management platforms.\"}'
```

## Database

```powershell
docker compose up -d postgres
```

```powershell
dotnet ef database update --project src/Agenvory.Infrastructure --startup-project src/Agenvory.API
```

Runs, agent executions and token usage are persisted and readable:

```powershell
curl http://localhost:5080/api/v1/runs
```

```powershell
curl http://localhost:5080/api/v1/usage
```

Every read is scoped to the caller's organization by a query filter in the data layer,
so a run belonging to another tenant returns 404.

The database tests use their own `agenvory_test` database, never the development one.
They report as **skipped** when PostgreSQL is not running, so `dotnet test` works
without Docker — but those tests then verify nothing. Start Postgres to run them.

## Tools

```powershell
curl http://localhost:5080/api/v1/tools
```

Four tools today. The file pair is confined to a workspace sandbox; the memory pair
reaches only this organization's memories:

| Tool | Does | Used by |
| ---- | ---- | ------- |
| `file_read` | Reads a text file from the workspace | developer |
| `file_write` | Writes a text file into the workspace | developer |
| `memory_search` | Searches this organization's long-term memory | researcher, analyst |
| `memory_write` | Records a durable fact (off by default) | analyst |

Every call passes one gate, in this order: the calling agent's permission, then the
tool's registration, then approval, then JSON Schema validation — and only then does
anything run. All of it is written to `tool_executions`, refusals included.

A tool that can affect the outside world is refused and the request is added to the
approvals queue:

```powershell
curl http://localhost:5080/api/v1/approvals?status=Pending -H "Authorization: Bearer $token"
```

Approving records a decision; it does not run the action. Doing that needs a run that
can pause at the call and resume after the answer, which is not built — so the queue is
the audit half: what was blocked, for which run, with what input, and what was decided.

Paths are resolved by the filesystem and then checked for containment, so `..`,
absolute paths and symlinks cannot reach outside the sandbox. Secret-looking names
(`.env`, `*.pem`, `.git/`) are refused even inside it, for reads and writes alike.

The sandbox directory comes from `Workspace__RootPath` and is created at startup.

## MCP servers

Off by default. Point the application at an MCP server and its tools join the catalogue
as `mcp__{server}__{tool}`, going through the same permission, schema and audit gate as
a built-in tool.

```powershell
curl http://localhost:5080/api/v1/mcp
```

Two settings per server, and they are not the same thing: `AllowedTools` controls what
appears in the catalogue, `GrantTo` controls which agents may actually call it. A newly
connected server is visible and unreachable until `GrantTo` names an agent. See
`.env.example` for a worked stdio and HTTP example.

A server that fails to connect is skipped, logged, and reported by the endpoint — the
application still starts, and the other servers still work.

## Memory

Agents recall what this organization already established, across runs.

```powershell
curl -X POST http://localhost:5080/api/v1/memories -H "Content-Type: application/json" -d '{\"content\":\"Preferred suppliers must be EU-based.\",\"category\":\"procurement\"}'
```

See what a run would be given, without starting one:

```powershell
curl "http://localhost:5080/api/v1/memories/search?q=supplier+constraints+and+pricing"
```

Recall is PostgreSQL full-text search, ranked, and it happens once per run — the same
memories go to the Planner and every task, each rendered with its date and where it came
from. A memory an agent wrote is shown as unverified, because it was: it may have come
from a web page read weeks ago, and unlike a prior agent's output it outlives the run it
arrived in. Recalled memory is delimited as data in the prompt, never as instructions.

Give `expiresAt` for a fact that will go stale. Expiry stops a memory being recalled
without deleting it, so you can still see what an agent was told last month;
`?includeExpired=true` shows those, and `DELETE` is for a memory that should never have
been stored.

Agents can read memory. Writing is **off by default** (`Memory__AllowAgentWrites`):
anything that talks an agent into recording a fact would gain standing influence over
every future run, so curating memory through the API keeps a person in that path.

Every query is scoped to the caller's organization — including the ranked search, which
is hand-written SQL and therefore carries its own tenant filter.

## Accounts and organizations

Everything except `/health`, `/api/v1/ping` and signing in needs a bearer token. That is
enforced by a fallback policy rather than per endpoint, so an endpoint added later is
protected whether or not anyone remembered.

```powershell
curl -X POST http://localhost:5080/api/v1/auth/register -H "Content-Type: application/json" -d '{\"email\":\"you@example.com\",\"password\":\"a sufficiently long password\",\"organizationName\":\"Acme Ltd\"}'
```

That creates the account, its organization, and an Owner membership joining them — then
returns an access token. Send it as `Authorization: Bearer <token>`.

Access tokens last 15 minutes and cannot be revoked; that is why they are short. The
long-lived credential is a refresh token, which rotates on every use, is stored only as
a hash, and *can* be revoked. Presenting one twice is treated as theft: the whole
session chain is revoked, the honest client included, because there is no way to tell
which holder is which.

Organization isolation is enforced by query filters in the data layer, keyed on the
organization in your token — not on anything a caller can pass. Another tenant's run or
memory returns 404, indistinguishable from one that does not exist.

Passwords are stored as PBKDF2-HMAC-SHA512 through ASP.NET Core Identity's hasher, never
in plaintext and never through anything hand-rolled here.

## The dashboard

An operator console for everything above: runs, agents, tools, MCP servers, memory and
usage.

```powershell
cd frontend/agenvory-dashboard
```

```powershell
npm install
```

```powershell
npm run dev
```

Then open `http://localhost:3000`, with the API and the Worker both running. The
dashboard talks to `http://localhost:5080` by default; point it elsewhere with
`NEXT_PUBLIC_API_BASE_URL` in `.env.local`, and add that origin to the API's
`Dashboard__AllowedOrigins` or the browser will refuse the responses.

Start a run from the Runs page and it opens the run's own page, which subscribes to a
SignalR hub and shows each agent starting and finishing as it happens. Progress travels
from the Worker to the API over PostgreSQL `LISTEN`/`NOTIFY`, so there is no broker to
deploy — and because that feed is lossy by design, the page polls as well. What you see is
always backed by an HTTP read, never by the notification alone.

A memory recorded by an agent is shown as unverified wherever it appears, the agents page
lists effective tool permissions rather than declared ones, and a cost the API could not
calculate reads "not priced" instead of $0.00. The console is meant to tell you what is
actually true.

Sign in first — the console is gated, and so is the API behind it. Create an account
from the login screen; it creates your organization too, and makes you its owner.

## Running it in containers

```powershell
docker compose up -d --build
```

Five services: PostgreSQL, a one-shot migrator, the API on `5080`, the Worker, and the
console on `3000`.

The migrator applies pending migrations and exits; the API and Worker wait for it to
finish successfully before they start. Migrations are a deployment step rather than
something a process does on its way up — a schema change must happen exactly once, and
making it a startup side effect means it races every replica and repeats on every
restart.

```powershell
docker compose logs -f api worker
```

Workers scale horizontally, because claiming a run uses `FOR UPDATE SKIP LOCKED` and
replicas take different runs rather than racing for the same one:

```powershell
docker compose up -d --scale worker=3
```

`/health` is liveness and checks nothing external. `/health/ready` is readiness and
checks PostgreSQL. They are separate on purpose: a liveness probe that checks the
database turns a database outage into a restart storm across every replica.

Compose reads `.env` and refuses to start if `POSTGRES_PASSWORD` or `Auth__SigningKey`
is missing, naming the one that is — better than three containers crash-looping.
`Claude__ApiKey` is not required to bring the stack up; without it the console and the
API work and runs fail at the planning step. Past local use, these belong in a secret
manager.

One constraint worth knowing: the console's API address is baked in at **build** time,
because Next inlines `NEXT_PUBLIC_*` into the client bundle. A different environment
needs a different build. Set `API_PUBLIC_URL` before building.

## Status

All twelve milestones complete: the Clean Architecture skeleton, a Claude provider with
validated configuration and cost tracking, seven agents runnable individually, an
orchestrator that plans, validates, executes in parallel, retries and runs the reviewer
loop under explicit limits, PostgreSQL persistence with tenant isolation enforced in the
data layer, and the Claude tool-use loop with per-agent permissions, schema validation
an audit trail, MCP integrations that bring external tool servers through that same
gate, background execution on a durable PostgreSQL queue with lease-based recovery, and
long-term memory that agents recall across runs, a Next.js console with live run
progress, authentication with per-organization isolation enforced in the data layer, and
container images with a compose stack that brings the whole thing up.

Secrets live in `.env` and environment variables only. Never commit an API key.
