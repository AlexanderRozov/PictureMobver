# Character Studio — milestone tracker

This document is the single progress tracker for the Character Studio implementation.
The technical scope and architecture are defined in [Character Studio Implementation](Character-Studio-Implementation.md).

- **Feature branch:** `feature/character-studio-comfyui`
- **Tracking issue:** [#40 — Integrate local ComfyUI-powered 2D Character Studio](https://github.com/AlexanderRozov/PictureMobver/issues/40)
- **Target:** PictureMobver / .NET 10 / Avalonia
- **Status legend:** `[ ]` not started · `[~]` in progress · `[x]` completed · `[!]` blocked

## Progress overview

| Milestone | Scope | Status | Completion gate |
|---|---|---:|---|
| M0 | Architecture, scope and project format | [~] | Manifest schema and semantic layer-role vocabulary reviewed and approved |
| M1 | ComfyUI connection and job infrastructure | [~] | Provider-neutral contracts, configurable client, typed failures and offline transport tests |
| M2 | Character project storage and image import | [ ] | Versioned manifest, safe paths, atomic writes, validated source import and recovery tests |
| M3 | AI-assisted decomposition and layer generation | [ ] | Versioned workflows, capability checks, editable proposal, validated masks/layers and explicit approval |
| M4 | Avalonia Character Studio editor | [ ] | Import/open workflow, canvas, layer controls, progress and cancellation |
| M5 | Rigging, expressions and animation | [ ] | Editable rig, deterministic runtime, deformation/expressions/physics and round-trip tests |
| M6 | Face tracking and desktop pet | [ ] | Opt-in local tracking, filtering/lip-sync, privacy controls and desktop window |

## M0 — Architecture and project format

**Goal:** Freeze the boundaries and durable project representation before feature implementation.

- [x] Inspect current architecture, conventions, composition root and image limits.
- [x] Create the feature branch from `main`.
- [x] Write the implementation contract and staged plan.
- [ ] Review and approve the project manifest schema.
- [ ] Review and approve the semantic layer-role vocabulary.
- [ ] Record any schema decisions in the implementation document before M1/M2 depend on them.

**Exit criteria**
- The manifest schema has explicit versioning, stable IDs, relative asset paths and validation rules.
- Layer roles and ordering semantics are documented.
- No unresolved architecture decision blocks M1 or M2.

## M1 — ComfyUI connection and job infrastructure

**Goal:** Connect to a user-managed ComfyUI instance without coupling Application/Core to ComfyUI.

- [x] Define provider-neutral AI capability, generation request/job and provider lifecycle contracts in Application.
- [x] Add configurable ComfyUI endpoint/settings with source-generated JSON metadata.
- [x] Implement health/system stats and node capability discovery.
- [x] Implement source image upload, prompt submission, history retrieval and output download.
- [x] Implement caller cancellation, request timeouts, response-size bounds and ComfyUI interrupt.
- [x] Map backend failures to typed categories (unavailable, timeout, rate limit, invalid workflow, missing nodes/model, rejected request, invalid response and oversized output).
- [x] Register the backend and settings store in `DesktopComposition`.
- [~] Add offline tests using a fake `HttpMessageHandler`; tests are authored but have not yet been executed.

**Exit criteria**
- [x] Connection status and node capability discovery are available without submitting a generation job.
- [x] A workflow can be submitted, its history retrieved and its output downloaded through the client.
- [~] Cancellation, malformed responses, HTTP errors and size limits have offline tests authored; execution remains pending.
- [x] No reflection-based JSON serialization is introduced for persisted ComfyUI settings.

## M2 — Character project storage and import

**Goal:** Create durable, recoverable character projects independently of the AI backend.

- [ ] Finalize and implement the versioned project manifest.
- [ ] Implement project creation/open/save and atomic manifest/asset writes.
- [ ] Implement safe relative-path resolution and traversal protection.
- [ ] Import source images with signature, dimensions (maximum 10,000 × 10,000), memory and hash validation.
- [ ] Implement layer asset catalog and preview composition.
- [ ] Implement recovery/validation for missing, corrupt or mismatched assets.
- [ ] Add storage, import, recovery and round-trip tests.

**Exit criteria**
- A project can be created, closed and reopened with stable asset references.
- Failed writes cannot leave a manifest pointing at incomplete assets.
- Invalid paths and oversized/corrupt images are rejected safely.

## M3 — AI-assisted decomposition

**Goal:** Turn a flat reference image into an editable, reviewable layer proposal.

- [ ] Add versioned ComfyUI workflow templates and workflow capability validation.
- [ ] Add analysis/decomposition request and provider-neutral proposal models.
- [ ] Implement mask/segmentation-based extraction.
- [ ] Add optional inpainting/reconstruction for occluded regions.
- [ ] Track uncertain or reconstructed areas and provide alpha/checkerboard QA.
- [ ] Allow users to edit names, roles, visibility and ordering before acceptance.
- [ ] Commit accepted outputs atomically only after validation.
- [ ] Add workflow mapping, invalid output and proposal validation tests.

**Exit criteria**
- The original image remains immutable.
- AI output is a proposal, not silently committed project state.
- Unsupported nodes/models are diagnosed before queueing.
- The UI does not claim hidden pixels were recovered when they were not.

## M4 — Avalonia Character Studio editor

**Goal:** Provide the first usable editing workflow.

- [ ] Add Character Studio view, controller and state.
- [ ] Add create/import/open project navigation.
- [ ] Add canvas rendering, zoom and pan.
- [ ] Add layer list with visibility, opacity, ordering and selection.
- [ ] Add operation progress, cancellation and actionable errors.
- [ ] Add layer replacement/regeneration entry points.
- [ ] Add UI/controller tests where supported by existing test conventions.

**Exit criteria**
- A user can import an image, inspect the layer proposal, edit the stack and save/reopen the project.
- UI code delegates all business operations to Application.
- Long-running operations do not block the UI thread.

## M5 — Rigging and animation

**Goal:** Animate the approved layer stack with a native PictureMobver runtime.

- [ ] Finalize rig, mesh and parameter schemas.
- [ ] Implement mesh deformation and Bézier FFD.
- [ ] Implement parent/child forward kinematics.
- [ ] Implement parameter-driven eye gaze, blink, mouth and expression blending.
- [ ] Implement bounded hair/accessory spring physics.
- [ ] Add deterministic preview controls and pause/reset.
- [ ] Add save/load round-trip and rendering/runtime tests.

**Exit criteria**
- Rig and animation data survive save/reopen.
- Runtime update is deterministic for a fixed input/time step.
- Physics and deformation have bounded work and validated input.

## M6 — Face tracking and desktop pet

**Goal:** Add optional real-time interaction after the editor and rig runtime are stable.

- [ ] Add local MediaPipe tracking adapter.
- [ ] Map supported tracking output to the rig parameter model, including documented ARKit 52 mapping where available.
- [ ] Add One Euro filtering and tracking-loss behavior.
- [ ] Add optional local microphone lip-sync behind explicit permission/activation.
- [ ] Add privacy controls and clear camera/microphone activity state.
- [ ] Add transparent always-on-top desktop-pet window and lifecycle controls.
- [ ] Add adapter and lifecycle tests; document manual device validation.

**Exit criteria**
- Camera and microphone are never activated without explicit user action.
- Tracking can be stopped immediately and gracefully handles device loss.
- Desktop-pet mode can be disabled without affecting the editor/project data.

## Cross-milestone quality gates

- [ ] Preserve the Core → Application → Infrastructure → App dependency direction.
- [ ] Keep existing Gallery, Local Library, tags, downloads and duplicate detection behavior unchanged.
- [ ] Use cancellation tokens and bounded concurrency/I/O for long-running work.
- [ ] Use source-generated JSON metadata for persisted and API DTOs; retain Native AOT compatibility.
- [ ] Validate all imported/generated images and enforce the 10,000 × 10,000 maximum dimension.
- [ ] Add focused tests with each milestone; run the full suite at integration checkpoints.
- [ ] At final delivery, run Release build, full test suite and Native AOT publish; report manual ComfyUI/GPU checks separately.

## Update protocol

1. Update this tracker in the same commit/PR as the implementation work.
2. Mark a task `[x]` only when its code/docs are present and its applicable verification has passed.
3. Mark work `[~]` while implementation or verification is incomplete; use `[!]` with a short reason when blocked.
4. Add commit/PR references and test/build results to the relevant milestone section when it is completed.
5. Do not mark a milestone complete solely because its code compiles; its exit criteria must be met.
