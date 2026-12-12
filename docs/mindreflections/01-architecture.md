# 01. Architecture

## Processes
```
PictureMobver.App (embedded Character Studio) ──┐
mref (CLI) ─────────────────────────────────────┼─ HTTP + SSE on loopback ─▶ mref-host (.NET 10)
mref-mcp (stdio) ◀── AI agent ──────────────────┘                             │
                                  ┌──────────────────┬──────────────────┤
                                  ▼                  ▼                  ▼
                        ComfyUI (Python venv)  Blender --background  pm_native (C++)
```
The daemon is the only writer of MindReflections state. Front ends hold no business logic.

## Projects
Separate solution `MindReflections/MindReflections.sln`; see [06-integration.md](06-integration.md).
```
MindReflections/src/
  PictureMobver.MindReflections.Core            M01, M03 (rules), contracts
  PictureMobver.MindReflections.Application     M05, M06, M10–M15 use cases and stages
  PictureMobver.MindReflections.Infrastructure  M02, M04, M07, adapters
  PictureMobver.MindReflections.Contracts       HTTP/SSE DTOs, source-generated JSON
  PictureMobver.MindReflections.Client          typed daemon client
  PictureMobver.MindReflections.Host / .Cli / .Mcp    M19–M21
  PictureMobver.MindReflections.Client / .Contracts  typed AOT-safe API client
  PictureMobver.MindReflections.Export.Gltf / .Unity / .Unreal
MindReflections/native, python, recipes, profiles, policy, integrations, tests
shared/PictureMobver.Bridge                     selection/provenance package contract
PictureMobver.App                               embedded Character Studio UI via Client
```

## Dependency rules
```
Host ─▶ Infrastructure ─▶ Application ─▶ Core
Infrastructure ─▶ PictureMobver.Bridge
Host ─▶ Export.* ─▶ Application
App, Cli, Mcp ─▶ Client ─▶ Contracts
```
`Core` references only the BCL. No MindReflections project references `PictureMobver.Core`, `.Application`, `.Infrastructure` or `.App`.

## Main flow
1. Front end creates a project and a reference set (M04). Policy records findings (M03).
2. Analysis produces a `StyleBrief` (M05).
3. `run_start` expands a recipe into stage executions (M06).
4. The scheduler leases the GPU; stages call ComfyUI (M07), Blender or `pm_native`.
5. Outputs become immutable artifacts (M02). QA attaches reports (M14).
6. A human gate accepts a candidate; M15 builds a `.pmasset` release.
7. An exporter plans, shows the diff, then applies (M16–M18).

## Failure model
- Daemon crash: on start, `Running` stages without committed outputs return to `Queued`.
- ComfyUI crash: restart once, retry the stage; second failure is reported with the log tail.
- Out of VRAM: recorded degradation ladder (M06). Never silently lower quality.
- UI disconnect: state is read from the database; events are only notifications.
