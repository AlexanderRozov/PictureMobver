# M22. Embedded Character Studio UI
**Path:** `src/PictureMobver.App/Features/CharacterStudio` · **Depends on:** M19 typed client and Character API contract

## Product decision
The Character Studio editor is part of the existing PictureMobver Avalonia application. Do not create `PictureMobver.MindReflections.App` or a second desktop application. MindReflections remains a headless local daemon; its `IMrefClient` is the only integration surface used by the editor.

## Feature structure
Follow the existing PictureMobver feature convention: View + Controller + immutable ViewState / services. Keep business logic in MindReflections use cases and persistence in the daemon. Do not call ComfyUI, write workflow JSON, read the Mref database or manipulate daemon files from UI code-behind.

## Screens / workspace
| Area | Content | Main interactions |
|---|---|---|
| Character projects | recent projects, source image, backend state | create, open, import |
| Canvas | composite preview, zoom, pan, checkerboard | select, inspect, compare |
| Layers | semantic parts, visibility, opacity, z-order, confidence/reconstruction markers | reorder, rename, toggle, accept |
| AI analysis | detected parts, masks, uncertain regions, missing capabilities | analyze, regenerate, cancel |
| Reconstruction review | original vs reconstructed pixels, alpha and occlusion overlays | accept/reject per layer |
| Rig editor | bones, pivots, mesh and deformation handles | edit and preview rig |
| Animation | parameters, expressions, timeline and physics preview | play, pause, reset, save |
| Backend status | Mref daemon, ComfyUI, required model/workflow capabilities | connect, retry, diagnostics |

## Interaction rules
- Opening PictureMobver or the editor does not start generation automatically.
- The editor remains usable for local inspection while Mref is unavailable; AI actions show an actionable unavailable state.
- Long-running requests are cancellable and report immutable progress snapshots.
- Reload authoritative project/operation state after reconnect; SSE is notification-only.
- Do not claim hidden pixels were reconstructed unless the proposal records the generated/reconstructed artifact.
- Camera access is always explicit and opt-in.
- Strings in English and Russian resources. Virtualised lists and bounded image decode.

## Acceptance
- View/controller tests use a fake `IMrefClient`.
- Every view shows a clear state when daemon/backend is unavailable.
- A user can create/open a character project, import an image, inspect an editable decomposition proposal, and save accepted layer metadata without leaving PictureMobver.
- No UI code references ComfyUI transport types or MindReflections Infrastructure.

## Work packages
- **WP22-01** (M3, L): Embedded editor shell, projects, canvas, layer stack, backend status. Done when: view-model/controller tests. Depends on: WP19-03 and Character API contracts.
- **WP22-02** (M3, L): Decomposition review, rig editor and animation workspace. Done when: editor round-trip and interaction tests. Depends on: WP22-01, Character Pipeline stages.
