# Character Studio — implementation plan

Status: approved architecture; M1 implementation in progress.
Target: PictureMobver C# / .NET 10 / Avalonia.
Working branch: `feature/character-studio-comfyui`.
Base: `main` at `c0232a19b7d9b93f0fdcc9d419ed4a419d086d51`.

> **Progress tracking:** use [Character Studio — milestone tracker](Character-Studio-Milestones.md) as the single source of truth for milestone status, task completion and verification results. Update it in the same commit/PR as implementation changes.


## 1. Product scope

Add a self-contained Character Studio feature to PictureMobver. The first target is a 2D layered character that can be imported from a single reference image, decomposed into editable RGBA layers, rigged, animated and previewed. Face tracking and desktop-pet behavior are later milestones.

The feature must remain independent of Gallery and Local Library workflows. It may import an image from Local Library and export completed character renders/assets back to the library through existing media registration contracts. It must not change gallery providers, download queues, tag persistence or duplicate-index semantics.

## 2. Chosen AI backend

ComfyUI is the first concrete image-generation backend. It is a locally hosted service; PictureMobver does not install Python, PyTorch, CUDA, model weights or custom nodes automatically.

Default endpoint: `http://127.0.0.1:8188/`, editable in settings. The endpoint must be configurable and connection-tested. Do not silently assume that a remote ComfyUI instance is local or trusted.

ComfyUI integration uses its documented native API:
- `GET /system_stats` and `GET /object_info` for availability and node capability discovery.
- `POST /upload/image` for source/reference images.
- `POST /prompt` for submitting API-format workflow graphs.
- `GET /history/{prompt_id}` to observe completion and retrieve output metadata.
- `GET /view` to download output image bytes.
- `POST /interrupt` for cancellation of the active execution, only when the submitted prompt is known to be running.

The adapter must not scrape ComfyUI's browser UI. Keep the API base URI configurable because compatible deployments may expose a reverse-proxy prefix. Validate endpoint schemes and avoid sending user images or credentials to an untrusted host without explicit configuration.

Official API reference: https://github.com/Comfy-Org/docs/blob/main/development/comfyui-server/comms_routes.mdx
Official API example: https://github.com/Comfy-Org/ComfyUI/blob/master/script_examples/websockets_api_example.py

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
Own implementations:
- ComfyUiClient: HTTP transport, endpoint validation, typed error mapping, upload, queue, history, interrupt and output download.
- ComfyUiWorkflowCatalog: versioned API-format workflow templates and explicit node/input mappings.
- ComfyUiCharacterGenerationProvider: maps provider-neutral generation requests to selected workflow templates.
- Local project asset store and atomic manifest persistence.
- SkiaSharp-based layer compositing and preview rendering where appropriate.
- Rig runtime math/physics implementation behind Application contracts.

Use injected HttpClient/HttpMessageHandler, CancellationToken on all asynchronous I/O, bounded response sizes and source-generated JSON metadata. No reflection-based JSON serialization. Never store API keys in repository files or logs.

### App
Own Avalonia windows, editor controls, file pickers, dialogs, UI dispatch and transient bitmap lifetime. Use Feature View + Feature Controller + Feature State. The controller delegates to Application and renders immutable progress snapshots. Do not put workflow orchestration, HTTP calls, image generation logic or durable project state in code-behind.

All concrete registrations remain in DesktopComposition. Do not pass the entire composition root into the feature controller; provide a narrow CharacterStudioControllerServices dependency bundle or direct constructor dependencies.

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

## 8. Milestones

### M0 — architecture and project format
- [x] Inspect current main architecture, conventions, composition root and image limits.
- [x] Create feature branch from latest main.
- [x] Record the implementation contract and staged delivery plan.
- [ ] Review/approve project manifest schema and layer-role vocabulary.

### M1 — ComfyUI connection and job infrastructure
- [ ] Provider-neutral AI capability and generation contracts in Application.
- [ ] ComfyUI settings and source-generated persistence metadata.
- [ ] HTTP client: health/system stats, object info, image upload, queue, history, output download and cancellation.
- [ ] Typed failures for unavailable server, invalid workflow, missing nodes, model missing, rejected prompt, timeout, cancellation and invalid output.
- [ ] Offline tests with fake HttpMessageHandler and fixture responses.

### M2 — project storage and import
- [ ] Versioned project manifest and atomic project store.
- [ ] Source image import with dimension/memory validation and hash.
- [ ] Layer catalog, preview composition and project recovery tests.

### M3 — AI decomposition
- [ ] Versioned ComfyUI workflow templates and capability validation.
- [ ] Analysis/decomposition request and editable proposal.
- [ ] Mask/layer extraction, inpainting refinement and alpha QA.
- [ ] User approval before committing generated assets.

### M4 — Character Studio editor
- [ ] Avalonia view/controller/state and project navigation.
- [ ] Layer panel, canvas, zoom/pan, visibility/opacity/order controls.
- [ ] Layer replacement/regeneration and operation progress/cancellation.

### M5 — rig and animation
- [ ] Rig data schema and mesh editor.
- [ ] Runtime deformation, forward kinematics and expressions.
- [ ] Hair/cloth physics and deterministic preview.
- [ ] Save/load round-trip and rendering tests.

### M6 — face tracking and desktop pet
- [ ] Local MediaPipe integration and ARKit 52 mapping.
- [ ] One Euro filtering and optional local microphone lip-sync.
- [ ] Privacy mode and transparent always-on-top desktop window.


## 11. Current implementation status

M1 has started on `feature/character-studio-comfyui`:
- Application now defines provider-neutral backend capability and generation/job lifecycle contracts.
- Infrastructure contains the ComfyUI HTTP client for system stats, node discovery, image upload, prompt submission, history retrieval, output download and interrupt.
- ComfyUI transport requests have bounded timeouts and response sizes, caller cancellation, and typed failure categories.
- App persists the ComfyUI endpoint using source-generated JSON metadata and registers the backend in `DesktopComposition`.
- Offline HTTP-client tests have been added. They have **not yet been executed**, so M1 remains in progress.

The Character Studio settings UI, workflow templates, ComfyUI generation-provider implementation and end-to-end generation flow are not complete yet. These remain part of the upcoming editor/workflow milestones; do not treat the presence of the HTTP client as proof that character generation is usable.

## 9. Non-goals for the first milestone

- No Python worker or Python code embedded into PictureMobver.
- No automatic installation of ComfyUI, Python, CUDA, model weights or custom nodes.
- No dependence on cloud generation APIs.
- No Live2D Cubism SDK dependency or claim of Cubism file compatibility.
- No face-camera activation without explicit user action and visible camera state.
- No changes to existing gallery providers, download workflows, Local Library tag/duplicate semantics or media database schema.

## 10. Acceptance criteria

A milestone is complete only when:
- Its Application use cases run without constructing Avalonia controls.
- Infrastructure is injected through narrow contracts and registered in DesktopComposition.
- All network/filesystem/image operations are cancellable and bounded.
- JSON uses source-generated metadata and remains Native-AOT compatible.
- Project files are validated and atomically persisted.
- Unit tests cover success, invalid input, cancellation, unavailable backend, malformed responses, missing nodes/models and corrupted outputs as applicable.
- Release build, full test suite and Native AOT publish are run at the final verification stage. Manual ComfyUI/GPU checks are reported separately and never inferred from unit tests.
