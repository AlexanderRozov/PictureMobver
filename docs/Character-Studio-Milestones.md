# Character Studio — milestone tracker

Single source of truth for Character Studio progress. Architecture: [Character Studio Implementation](Character-Studio-Implementation.md). MindReflections integration: [06-integration](mindreflections/06-integration.md), [M22 embedded editor](mindreflections/modules/M22-ui.md), [M23 Character Pipeline](mindreflections/modules/M23-character.md).

- **Feature branch:** `feature/character-studio-comfyui`
- **Tracking issue:** [#40 — Integrate local ComfyUI-powered 2D Character Studio](https://github.com/AlexanderRozov/PictureMobver/issues/40)
- **Target:** PictureMobver / .NET 10 / Avalonia / Native AOT
- **Decision:** editor embedded in PictureMobver; MindReflections is a headless local AI/pipeline service.
- **Status:** [ ] not started · [~] in progress · [x] completed · [!] blocked

## Progress overview

| Milestone | Scope | Status | Completion gate |
|---|---|---:|---|
| M0 | Architecture and ownership alignment with MindReflections | [x] | Embedded editor decision and boundaries documented |
| M1 | AI backend boundary and typed client | [~] | No direct ComfyUI coupling in editor; fake-host and transport tests pass |
| M2 | Local CharacterProject storage and image import | [~] | Versioned manifest, safe paths, atomic writes, image validation and recovery |
| M3 | Character understanding and decomposition | [ ] | Editable semantic proposal with masks, confidence and occlusion metadata |
| M4 | Layer reconstruction and editor workflow | [ ] | Review/accept flow, independent RGBA layers and persistent editor stack |
| M5 | Rigging and animation | [ ] | Editable rig, deterministic runtime, expressions and bounded physics |
| M6 | Embedded editor completion and export | [ ] | Full workflow usable in PictureMobver; project round-trip and export verified |
| M7 | Face tracking and desktop pet | [ ] | Opt-in local tracking, privacy controls and desktop interaction |

## M0 — Architecture and ownership alignment

- [x] Read MindReflections v0.3 architecture, contracts, signatures, M05/M07/M12/M13 and integration design.
- [x] Choose embedded Character Studio editor inside PictureMobver.
- [x] Keep MindReflections headless; no separate MindReflections Avalonia app.
- [x] Define ownership: PictureMobver owns editable character project/editor; MindReflections owns inference, GPU scheduling, generated artifacts and pipeline execution.
- [x] Define typed client/API boundary; forbid direct ComfyUI calls from UI.
- [x] Add M23 Character Understanding, Decomposition and Rigging specification.
- [x] Update MindReflections architecture, integration, M19 and M22 docs.
- [x] Record that M05 embeddings are not anatomy/segmentation and that hidden pixels require segmentation/inpainting plus human review.

**Exit:** architecture decision is documented; no separate editor or duplicate ComfyUI integration is planned.

## M1 — AI backend boundary and typed client

**Goal:** Replace the temporary direct-ComfyUI integration with the final MindReflections client boundary while retaining offline testability.

- [~] Provider-neutral AI request/job contracts have been drafted in PictureMobver Application.
- [~] Direct ComfyUI transport spike exists in PictureMobver Infrastructure; treat as transitional, not final architecture.
- [ ] Execute and fix the existing ComfyUiClient offline tests.
- [ ] Implement/consume the typed, source-generated MindReflections client contract.
- [ ] Add daemon launcher/health handshake and loopback authentication contract.
- [ ] Add fake-host tests for health, operation submission, progress/reconnect, output retrieval and cancellation.
- [ ] Remove direct ComfyUI settings/client registration from PictureMobver once Mref client is available.
- [ ] Verify Native AOT publish of PictureMobver with the client DTOs.

**Exit:** Character Studio UI and Application cannot reference ComfyUI node classes, endpoint paths or workflow JSON. Tests use fake host/backend; manual GPU smoke is tracked separately.

## M2 — Local CharacterProject storage and image import

**Goal:** Durable editor document independent of AI runtime availability.

- [x] Add versioned `.character` manifest and initial semantic role vocabulary.
- [x] Implement create/open/save for project manifest and immutable source image.
- [x] Add atomic source/manifest writes, relative-path containment and reparse-point rejection.
- [x] Validate hashes, image signatures, encoded dimensions (10,000 px maximum) and decoded preview bounds.
- [x] Preserve immutable original source and stable IDs for layers/assets.
- [~] Add source-generated JSON metadata and storage tests; authored but not executed.
- [ ] Add recovery diagnostics and migration handling for future schema versions.

**Exit:** project survives close/reopen; failed writes cannot expose a manifest referencing incomplete assets. Initial create/open/save implementation is present; tests and recovery diagnostics remain pending.

## M3 — Character understanding and decomposition

**Goal:** Turn a flat image into a structured, editable analysis proposal.

- [ ] Add CharacterAnalysisProposal contracts: pose/keypoints, subject bounds, semantic parts, relationships/occlusion order, confidence and warnings.
- [ ] Add versioned MindReflections character workflows and capability/model checks.
- [ ] Use M05/DINOv2 only for embeddings/style/reference similarity, not as anatomy segmentation.
- [ ] Integrate verified pose/keypoint and segmentation models/workflows behind pipeline stages.
- [ ] Produce masks and layer extraction proposals with stable semantic roles.
- [ ] Record source pixel provenance: extracted, inferred or reconstructed.
- [ ] Add fake inference tests and fixture-based deterministic proposal validation.

**Exit:** a proposal contains validated masks and confidence/occlusion metadata; no output is silently accepted.

## M4 — Layer reconstruction and editor workflow

**Goal:** Build correct independent RGBA layers and make the result reviewable inside PictureMobver.

- [ ] Add occlusion reconstruction/inpainting only for genuinely hidden regions.
- [ ] Keep reconstructed regions distinguishable from original pixels.
- [ ] Reuse M12 sprite alpha cleanup/pivot/atlas helpers where compatible.
- [ ] Add QA for alpha halos, overlap/order, missing pixels, bounds and image memory.
- [ ] Implement embedded Character Studio view/controller/state.
- [ ] Add canvas zoom/pan, checkerboard, original/result comparison and layer list.
- [ ] Support split/merge, rename, semantic role, visibility, opacity and z-order edits.
- [ ] Add per-layer accept/reject and atomic import into the local project.
- [ ] Add UI/controller tests with a fake MindReflections client.

**Exit:** user can inspect and edit proposed layers; accepted layers reopen correctly. Unseen pixels are never presented as recovered unless reconstruction is recorded.

## M5 — Rigging and animation

- [ ] Finalize rig/bone/mesh/deformer/parameter schemas.
- [ ] Generate editable rig proposals from pose/keypoints and layer structure.
- [ ] Implement forward kinematics and mesh deformation.
- [ ] Implement Bézier FFD for face/hair/cloth.
- [ ] Implement blink, gaze, mouth and expression parameters.
- [ ] Implement bounded spring physics for hair/accessories.
- [ ] Add deterministic fixed-timestep preview, pause and reset.
- [ ] Add rig/animation round-trip and runtime tests.

**Exit:** rig and animation data survive project round-trip; runtime is deterministic and bounded.

## M6 — Embedded editor completion and export

- [ ] Integrate project browser/import from Local Library without changing gallery semantics.
- [ ] Complete review, layer, rig and animation editor workflows.
- [ ] Add preview export and character package/export contract.
- [ ] Verify image limits, AOT, Release build and complete test suite.
- [ ] Perform manual end-to-end ComfyUI GPU smoke test and record model/workflow versions, VRAM and runtime.
- [ ] Update user documentation and diagnostics.

**Exit:** a user can import one image, analyze, review/reconstruct, edit layers, rig, animate, save/reopen and export without leaving PictureMobver.

## M7 — Face tracking and desktop pet

- [ ] Add opt-in face tracking provider and explicit camera permission/state.
- [ ] Map tracking output to rig parameters with smoothing and loss-of-tracking recovery.
- [ ] Add lip-sync input abstraction.
- [ ] Add desktop-pet window mode, input and performance limits.
- [ ] Add privacy and camera lifecycle tests.

**Exit:** tracking is opt-in, visibly active, stoppable and never starts just by opening a project.

## Cross-project dependency map

| Character Studio area | MindReflections reuse |
|---|---|
| AI orchestration / ComfyUI / GPU lease | M06, M07, M08, M19 |
| Reference/style analysis | M04, M05 |
| Alpha cleanup, pivot, atlas | M12 |
| Temporal matte and motion QA (later) | M13 |
| Artifact storage and QA | M02, M14 |
| Embedded editor UI | M22 (implemented in PictureMobver.App) |
| Character understanding, semantic layers, occlusion, rig | M23 |

## Verification log

| Date | Command / check | Result |
|---|---|---|
| Pending | `dotnet test` for current ComfyUI transport tests | Not run in this environment |
| Pending | PictureMobver Release build and Native AOT publish | Not run |
| Pending | MindReflections fake-host integration tests | Not implemented |
| Pending | Manual local ComfyUI/GPU character workflow | Not run |
