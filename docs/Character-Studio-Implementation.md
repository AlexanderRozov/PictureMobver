# Character Studio — implementation plan

Status: embedded-editor architecture approved; initial ComfyUI transport spike exists, but M1 must be realigned to the MindReflections client boundary.
Target: PictureMobver C# / .NET 10 / Avalonia.
Working branch: `feature/character-studio-comfyui`.
Base: `main` at `c0232a19b7d9b93f0fdcc9d419ed4a419d086d51`.

> **Progress tracking:** use [Character Studio — milestone tracker](Character-Studio-Milestones.md) as the single source of truth for milestone status, task completion and verification results. Update it in the same commit/PR as implementation changes.


## 1. Product scope

Add a self-contained Character Studio feature to PictureMobver. The first target is a 2D layered character that can be imported from a single reference image, decomposed into editable RGBA layers, rigged, animated and previewed. Face tracking and desktop-pet behavior are later milestones.

The feature must remain independent of Gallery and Local Library workflows. It may import an image from Local Library and export completed character renders/assets back to the library through existing media registration contracts. It must not change gallery providers, download queues, tag persistence or duplicate-index semantics.

## 2. AI backend and process boundary

ComfyUI is the first concrete local inference backend, but it belongs to MindReflections M07. PictureMobver must not own a second ComfyUI client, construct ComfyUI workflow graphs or manage GPU scheduling. The embedded editor talks to the headless MindReflections service through its typed, AOT-safe client and versioned API. MindReflections owns the ComfyUI process/client, workflow catalog, model registry, GPU lease, inference lifecycle and artifact store.

ComfyUI's documented API includes `/system_stats`, `/object_info`, `/upload/image`, `/prompt`, `/history/{prompt_id}`, `/view`, `/interrupt` and WebSocket progress. These are implementation details of M07 and must not leak into PictureMobver Core, Application or UI.

The endpoint is configurable in MindReflections setup. Do not silently assume that a remote ComfyUI instance is local or trusted. No Python/PyTorch/CUDA/weights/custom nodes are installed by PictureMobver. Official API reference: https://github.com/Comfy-Org/docs/blob/main/development/comfyui-server/comms_routes.mdx

## 3. Architecture and ownership

Keep the existing four-project architecture; do not add a new project until there is a concrete dependency or deployment reason.

### Core
Own stable, provider-neutral character data:
- CharacterProject identity and metadata.
- CharacterCanvas dimensions and coordinate system.
- CharacterLayer identity, semantic role, z-order, visibility, opacity, blend mode and source asset reference.
- CharacterRig, rig parameters and mesh/deformer data.
- CharacterExpression and animation parameter values.
- CharacterAsset references and content hashes.

Core must not reference Avalonia, SkiaSharp, HttpClient, ComfyUI DTOs, JSON workflow node IDs or filesystem paths as durable identity.

### Application
Own product use cases and lifecycle:
- Create/import character project.
- Analyze source image and produce a decomposition proposal.
- Generate or refine selected layers.
- Validate and commit generated layer assets into a project.
- Create/update rig and expression data.
- Render/export requests and immutable progress snapshots.
- Cancellation, operation identity, bounded concurrency and recovery semantics.

Application contracts describe capabilities and typed requests/results. No ComfyUI endpoint paths, node classes or raw API DTOs may leak into Core or UI.

### Infrastructure
PictureMobver Infrastructure owns local editor-project persistence, image validation/decoding and preview/compositing adapters. It does **not** own ComfyUI transport or generation workflow orchestration. Those live in MindReflections M07/M23 and are accessed only through the typed client. Use CancellationToken, bounded I/O, source-generated JSON metadata, atomic writes and path traversal protection. No reflection-based JSON serialization.

### App — embedded Character Studio
The editor is a feature inside the existing PictureMobver Avalonia app. Use Feature View + Feature Controller + immutable Feature State. Views/controllers call PictureMobver Application use cases and the typed MindReflections client; no direct ComfyUI HTTP or workflow JSON. Keep editor interactions (selection, visibility, opacity, z-order, zoom/pan, manual layer metadata) responsive locally. Long AI operations are remote-to-the-host but local to the machine, cancellable and progress-reporting. Register dependencies in DesktopComposition; use narrow controller services.

## 4. ComfyUI workflow strategy

Do not hardcode a single checkpoint, custom-node pack or node graph into C#.

Store versioned workflow templates as repository-owned JSON resources under Infrastructure. Each template declares:
- Stable workflow ID and schema version.
- Supported operation (initially image analysis/decomposition assistance, transparent-part generation, inpainting/refinement).
- Required node classes and required model families.
- Explicit named input bindings (source image, mask, positive/negative prompt, seed, dimensions).
- Output node IDs and expected output kinds.
- Capability requirements and documented optional custom nodes.

At connection time, compare template requirements with `/object_info`. Report missing node classes/models clearly before queueing. Do not silently rewrite unknown workflows or claim a workflow is supported merely because ComfyUI responds.

The first bundled workflows should use standard ComfyUI nodes wherever possible. Advanced segmentation may require a separately installed segmentation model/custom-node workflow. Model weights and custom nodes are user-managed and must be documented; no automatic downloads of large model weights in the initial release.

Treat ComfyUI outputs as untrusted input: validate image signatures, dimensions and decoded-memory budgets before importing. Enforce the repository's existing maximum encoded dimension of 10,000 px and the applicable working-set limits.

## 5. Character creation pipeline

The first end-to-end milestone is deliberately incremental:

1. Import a reference image and create a project with an immutable source asset.
2. Analyze the reference and produce an editable decomposition proposal. AI analysis is advisory; the user can rename, add, remove and reorder parts.
3. Produce masks/transparent layers for the initial semantic set: back hair, body/torso, neck, face base, side hair, bangs, eyes, brows, mouth, arms and accessories when detectable.
4. Where the source is a flat image, use mask extraction/segmentation first. Use ComfyUI inpainting/generation to reconstruct occluded pixels only where required. Never claim a clean separated layer if hidden pixels were not reconstructed.
5. Present a before/after stack preview and per-layer alpha checker. Preserve the untouched original source.
6. Commit accepted layer assets atomically and update the project manifest only after every referenced file is present and validated.

A single flat image cannot reliably reveal every hidden body/hair pixel. The UI must mark uncertain/reconstructed areas and allow manual correction. Do not promise fully automatic production-quality rigging from one arbitrary image.

## 6. Project format and persistence

Use a versioned project directory:
```
<CharacterName>.character/
  project.json
  source/
    original.png
  layers/
    <stable-layer-id>.png
  rig/
    rig.json
  animations/
    expressions.json
    timelines/
  previews/
    thumbnail.png
```

Project manifest stores relative paths only, stable IDs, dimensions, hashes, layer ordering, semantic roles and schema version. Never persist temporary ComfyUI URLs, prompt IDs as asset identity, absolute machine paths, credentials or model installation paths as required project dependencies.

Writes use temporary files plus atomic rename. Import/recovery validates paths remain inside the project root (prevent traversal), hashes, image signatures, dimensions and missing references. Future schema changes require explicit migration.

## 7. Runtime and rendering

Do not attempt to reproduce Live2D Cubism binary compatibility in the first version. Implement a native runtime:
- Layer stack compositing and stable z-order.
- 2D mesh deformation with a defined local coordinate system.
- Cubic Bézier FFD for face/hair/cloth regions.
- Forward kinematics for body → neck → head.
- Parameter-driven eye gaze, blink, mouth and expression blending.
- Bounded spring/pendulum physics for hair and accessories.
- Deterministic update step and pause/reset controls for reproducible editor previews.

SkiaSharp is already used by Infrastructure and is the initial 2D raster backend. Keep the renderer isolated behind a narrow contract so a GPU renderer can be added later without changing project data or Application workflows.

## 8. Milestones and progress tracking

The milestone definitions, task-level checklists, completion gates and current status are maintained in the single progress tracker: [Character Studio — milestone tracker](Character-Studio-Milestones.md). Update that document in the same commit/PR as implementation work. Do not maintain a second independent checklist here.

## 9. Current implementation status

The initial branch contains a direct ComfyUI HTTP transport spike, provider-neutral request records and offline HTTP tests. This is **not the final integration boundary**: direct ComfyUI settings/client registration in PictureMobver is transitional and must be replaced by the typed MindReflections client before M1 is complete. Tests have not been executed.

MindReflections documentation now defines a headless daemon/client and M23 Character Pipeline; no MindReflections runtime projects currently exist in this repository. M2 has started: Core character manifest records, an Application project-store contract, Infrastructure create/open/save persistence, atomic writes, safe relative paths, reparse-point rejection, SHA-256 verification and bounded image validation have been added. Persistence tests are authored but not executed.

Next: finish M2 validation/recovery and execute tests; implement the AOT-safe Mref client/launcher contract; add the embedded editor shell; then connect character analysis/decomposition. Do not claim end-to-end generation until the daemon, workflows and GPU smoke test exist.

## 10. Integration decision

The Character Studio editor is **embedded in PictureMobver**. MindReflections is a headless local processing service; no separate MindReflections desktop app is to be created. See [MindReflections integration decision](mindreflections/06-integration.md), [M22 embedded UI](mindreflections/modules/M22-ui.md) and [M23 Character Pipeline](mindreflections/modules/M23-character.md).

Ownership split:
- PictureMobver owns the editor and its durable editable `.character` project (manifest, layer order/visibility/opacity, rig and animation authoring data, local preview state).
- MindReflections owns inference runs, GPU scheduling, model/workflow management, immutable generated artifacts and pipeline QA.
- Communication is through the typed Mref client/API; import accepted artifact bytes into the local `.character` project with hashes. Never share SQLite databases or absolute host paths.

## 11. Non-goals for the first milestone

- No Python worker or Python code embedded into PictureMobver.
- No automatic installation of ComfyUI, Python, CUDA, model weights or custom nodes.
- No dependence on cloud generation APIs.
- No Live2D Cubism SDK dependency or claim of Cubism file compatibility.
- No face-camera activation without explicit user action and visible camera state.
- No changes to existing gallery providers, download workflows, Local Library tag/duplicate semantics or media database schema.

## 12. Acceptance criteria

A milestone is complete only when:
- Its Application use cases run without constructing Avalonia controls.
- Infrastructure is injected through narrow contracts and registered in DesktopComposition.
- All network/filesystem/image operations are cancellable and bounded.
- JSON uses source-generated metadata and remains Native-AOT compatible.
- Project files are validated and atomically persisted.
- Unit tests cover success, invalid input, cancellation, unavailable backend, malformed responses, missing nodes/models and corrupted outputs as applicable.
- Release build, full test suite and Native AOT publish are run at the final verification stage. Manual ComfyUI/GPU checks are reported separately and never inferred from unit tests.
