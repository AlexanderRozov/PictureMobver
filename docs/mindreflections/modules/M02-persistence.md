# M02. Persistence and artifact store
**Path:** `MindReflections.Infrastructure/Persistence`, `/Artifacts` · **Depends on:** M01

## Purpose
Implement repositories and `IArtifactStore` over `04-data.md`.

## Behaviour
- Numbered forward-only migrations applied at daemon start; back up the database before migrating.
- One connection factory: WAL, busy timeout, foreign keys on.
- `PutAsync`: stream to `tmp/`, hash while writing, atomic move to `artifacts/ab/<sha>`; an existing hash is reused.
- Stage outputs, `stage_artifact` rows and the `Succeeded` status commit in one transaction.
- GC keeps artifacts referenced by releases, frozen sets and the last 20 runs per project. Dry run lists sizes.
- `IEventStore`: append and `ReadAfter(sequence, limit)`; prune beyond 100k rows.

## Errors
`NOT_FOUND`, `CONFLICT` (duplicate idempotency key with different payload). Disk full is reported as non-retryable.

## Acceptance
- Kill the process during `PutAsync`: no partial file is visible as an artifact.
- Concurrent puts of the same content yield one file.
- Migration from empty and from each previous version is tested.
- GC never removes an artifact used by a release.

## Work packages
- **WP02-01** (M1, M): Schema, migrations, repositories, event store. Done when: migration and repository tests. Depends on: WP01-01.
- **WP02-02** (M1, M): Artifact store and GC. Done when: M02 acceptance. Depends on: WP02-01.
