# Contributing

## Branches

```
feature/*  ->  develop  ->  master
                  |            |
            staging images  production images
```

- **`master`** is what is deployed. Every commit on it is a release, so nothing lands
  here except a merge from `develop`.
- **`develop`** is the integration branch. Everything goes through it first — that is
  the whole point of having two: `master` stays releasable while work in progress
  accumulates somewhere else.
- **`feature/*`**, **`fix/*`**, **`chore/*`** branch from `develop` and return to it by
  pull request.

Nothing is pushed straight to `master`. If something has to reach production urgently,
it is still a branch and still a pull request — `hotfix/*` from `master`, merged to
`master` **and** back into `develop`, because a fix that only lands on one of them comes
back as a regression the next time the branches meet.

## Before opening a pull request

```powershell
dotnet build -warnaserror
```

```powershell
docker compose up -d postgres; dotnet test
```

```powershell
cd frontend/agenvory-dashboard; npm run typecheck; npm run lint; npm run build
```

Run the tests **with PostgreSQL up**. Without it the database tests skip, and skipping
is not passing — the tenant filters, the generated `tsvector`, the `LISTEN`/`NOTIFY`
round trip and the cascade behaviour have no other coverage. CI sets
`AGENVORY_REQUIRE_POSTGRES=1` so an unreachable database is a failure there rather than
a quiet skip, but locally it is on you to notice.

## What CI does

| Workflow | When | What |
| -------- | ---- | ---- |
| `ci.yml` | push and PR to `develop` / `master` | .NET build (warnings are errors) and test against a real PostgreSQL; dashboard typecheck, lint and build; all three images build |
| `release.yml` | push to `develop` / `master` | re-runs the tests, then publishes images to GHCR |
| `codeql.yml` | push, PR, and weekly | static analysis of C# and TypeScript |

`release.yml` re-runs the tests rather than trusting `ci.yml`'s result on the same
commit. The two can be triggered independently, and "it passed on a run nobody looked
at" is how a broken image reaches a registry.

Images are tagged by branch and by commit sha; `latest` only ever points at `master`.

## Migrations

```powershell
dotnet ef migrations add <Name> --project src/Agenvory.Infrastructure --startup-project src/Agenvory.API
```

Migrations are the source of truth for the schema — never change a database by hand.
Review the generated file before committing it: EF scaffolds a reasonable guess, not
necessarily the right one. The `MemoryRecall` migration is hand-edited to add a
generated column EF cannot express, and the `Authentication` one had its column default
corrected.

A deployment applies them as its own step (`Agenvory.API --migrate`), not on startup.

## Commit messages

A subject line that says what changed, then the **reasoning** — why this way and not
the obvious alternative, and what the trade-off costs. The diff already says what the
code does; it cannot say why the simpler thing was rejected, and that is the thing
somebody needs in six months.

If a bug was found by running the software rather than reading it, say so. Those are
the ones worth finding in a log later.

## Secrets

`.env` is git-ignored and must stay that way. `.env.example` documents every setting
with a placeholder value and no real one.

`Auth__SigningKey` and `POSTGRES_PASSWORD` are required to run. `Claude__ApiKey` is
optional — without it the application starts and everything except the model calls
works, which is deliberate so a contributor with no Anthropic account can still run
the thing.
