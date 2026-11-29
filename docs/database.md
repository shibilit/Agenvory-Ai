# Database

PostgreSQL 17. Database name `agenvory_db`. UUID primary keys, `TIMESTAMPTZ`
timestamps stored in UTC, JSONB for tool schemas and metadata.

EF Core migrations in `src/Agenvory.Infrastructure/Persistence/Migrations` are the
source of truth. `database.sql` documents the intended shape and can bootstrap a
scratch database by hand; where the two differ, the migrations win.

Snake_case naming comes from `EFCore.NamingConventions`, applied in
`AddAgenvoryPersistence` and in the design-time factory. Both must configure the
context identically — including the migrations history table, which keeps EF's default
name — or `dotnet ef database update` and the running application read different
histories and the app tries to re-apply every migration.

Guid primary keys are declared `ValueGeneratedNever`: the application sets them, because
a run id is needed before the insert to correlate the run, its executions and its usage
records. See the Persistence section of `CLAUDE.md` for why this matters to EF's change
tracking.

## Tables

| Table | Description |
| ----- | ----------- |
| organizations | Customer organizations (tenants) |
| users | Application users |
| organization_members | User-to-organization membership and role |
| agents | Configured AI agents |
| agent_runs | One multi-agent request end to end |
| agent_executions | A single agent turn inside a run |
| conversations | Chat sessions |
| messages | Chat messages |
| tools | Registered tools and their input schemas |
| agent_tools | Per-agent tool permissions |
| tool_executions | Tool invocation audit records |
| memories | Persistent contextual memory, with provenance, expiry and a full-text index |
| refresh_tokens | Sessions: rotating, revocable, stored only as a hash |
| usage_records | Token counts and estimated cost |
| approvals | Human approval requests for sensitive actions |

`workflows` and `workflow_steps` are deliberately not defined yet. They land with the
workflow module, so their shape can follow the real orchestrator task-plan model
instead of a guess made up front.

## Multi-tenancy

Every tenant-owned row carries `organization_id`, including child tables that could
reach it through a parent. Denormalizing it lets the query filters and indexes work
without a join, and means a child row cannot be written into the wrong tenant by a
missing join condition.

Isolation is enforced by global query filters in `AppDbContext`, keyed on
`ITenantContext.OrganizationId` — in the data layer, not in controllers. Not filtered,
on purpose: `organizations` (it is the tenant), `users` (one user can belong to several
organizations) and `tools` (a platform capability, gated per agent). `agent_tools` is
filtered through its agent.

A filter constrains reads only. Inserts must still set `organization_id`, which the
repositories take from `ITenantContext` and never from the caller.

Until Milestone 11 there is no authentication, so `ConfiguredTenantContext` resolves a
configured organization — seeded by the initial migration as
`00000000-0000-0000-0000-000000000001`. The mechanism is therefore live and exercised
now rather than switched on at the end.

Still to do before a multi-tenant launch: composite tenant-scoped unique constraints,
row-level security as a second line of defence, retention policies, and tenant-scoped
rate and token budgets.

## Local database

```powershell
docker compose up -d postgres
```

Credentials come from `.env`, which is git-ignored. Never commit a real password.

## EF Core

```powershell
dotnet ef migrations add InitialCreate --project src/Agenvory.Infrastructure --startup-project src/Agenvory.API
```

```powershell
dotnet ef database update --project src/Agenvory.Infrastructure --startup-project src/Agenvory.API
```
