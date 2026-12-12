# M01. Domain core
**Path:** `src/MindReflections/PictureMobver.MindReflections.Core`, `.Contracts` · **Depends on:** nothing · **Used by:** all

## Purpose
Turn `03-contracts.md` into code, plus pure domain rules. No I/O.

## Contents
- All types from `03-contracts.md`, one per file, in folders `References/ Projects/ Artifacts/ Recipes/ Inference/ Qa/ Releases/ Policy/ Errors/`.
- Ports implemented elsewhere: `IArtifactStore`, `IInferenceBackend`, `IPipelineStage`, `IEngineExporter`, `IProjectRepository`, `IReferenceRepository`, `IRunRepository`, `IReleaseRepository`, `IEventStore`.
- State machines `RunStateMachine`, `StageStateMachine`: a pure `TryTransition(from, to)`.
- `CanonicalJson`: sorted keys, invariant numbers; used for cache keys.
- `Contracts`: request and response DTOs for M19, `MrefJsonContext`.

## Stage transitions
`Queued→Admitted→Running→{Succeeded, Failed, Cancelled, WaitingForHuman}`; `WaitingForHuman→{Succeeded, Failed, Cancelled}`; `Failed→Queued` only if retryable; `Queued→{Skipped, Cancelled}`; `Admitted→{Queued, Cancelled}`; `Running→Queued` only during crash recovery.

## Acceptance
- Every legal and illegal transition is covered by a test.
- DTO round trip through source-generated JSON; an AOT publish of a sample consumer has no trim warnings.
- Architecture test: `Core` references only the BCL.

## Work packages
- **WP01-01** (M1, M): Freeze contracts and project skeleton. Done when: projects in solution and CI, contracts compile, architecture tests. Depends on: WP00-01.
- **WP01-02** (M1, S): State machines, canonical JSON, DTOs. Done when: M01 acceptance. Depends on: WP01-01.
