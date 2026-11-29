## What this changes

<!-- The behaviour that is different afterwards, not a list of files. -->

## Why

<!-- The decision behind it. If a reviewer would ask "why not the simpler thing?",
answer that here rather than in a review comment later. -->

## How it was verified

<!-- Tick what actually happened. An unticked box is information, not a failure. -->

- [ ] `dotnet test` passes locally, with PostgreSQL running (not skipped)
- [ ] `npm run typecheck && npm run lint && npm run build` passes, if the dashboard changed
- [ ] Exercised by hand against a running API — say how
- [ ] A migration was added and applied, if the schema changed

## Risk

<!-- What could this break, and what would you look at first if it did?
"Nothing" is an acceptable answer for a docs change and a suspicious one otherwise. -->

## Still open

<!-- Anything deliberately left undone, and why. Better written here than discovered. -->
