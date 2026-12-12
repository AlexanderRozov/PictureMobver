# 06. Integration with PictureMobver

**Decision for Character Studio:** the editor is embedded in the existing PictureMobver Avalonia application. MindReflections remains a headless local processing service and owns AI orchestration; it does not ship a second desktop editor.

This document supersedes the earlier decision that PictureMobver only exposes “Send to MindReflections” and “Open MindReflections” actions.

## Product boundaries

- **PictureMobver** owns the user-facing Character Studio editor, image selection from Gallery/Local Library, editor interactions, canvas/layer manipulation UI, rig/animation authoring UI, and app navigation.
- **MindReflections** owns durable generation projects/runs, reference analysis, model/workflow orchestration, ComfyUI, artifact storage, segmentation/reconstruction pipeline execution and QA.
- **PictureMobver.MindReflections.Client** is the typed, AOT-safe client used by PictureMobver. The UI calls Application-facing use cases through the client; it never talks to ComfyUI directly.
- **PictureMobver.Bridge** remains the small file/package contract for sending selections and provenance. It is not a second RPC protocol for Character Studio.
- PictureMobver remains fully usable if MindReflections is not installed or running. Character Studio displays an actionable unavailable state; ordinary gallery and library features are unaffected.

## Process topology

```
PictureMobver.exe (existing Avalonia app, Native AOT)
  Character Studio views / controllers / view state
       │
       ▼
  MindReflections.Client (typed HTTP + SSE, AOT-safe)
       │ loopback + per-user token
       ▼
mref-host.exe (headless .NET 10 daemon)
  Core → Application → Infrastructure
       │
       ├── IInferenceBackend → managed local ComfyUI
       ├── IArtifactStore → immutable content-addressed artifacts
       ├── IPipelineStage → analysis / segmentation / inpainting / QA
       └── persistence / scheduler / GPU lease
```

The existing `PictureMobver.MindReflections.App` may remain for general material/prop/sprite/motion workflows. It is not the Character Studio editor. Do not duplicate the Character Studio canvas, layer, rig or animation workspace there; that editor exists only inside PictureMobver.

## Dependency and ownership rules

- PictureMobver may reference only the stable client/contracts and the minimal Bridge contract; it must not reference MindReflections Core, Application or Infrastructure.
- The MindReflections daemon must not reference PictureMobver Core, Application, Infrastructure or App.
- The daemon is the only writer of MindReflections projects/runs and artifacts. PictureMobver is the only writer of its local `.character` editor projects.
- UI view models/controllers call `IMrefClient`; they do not call HTTP endpoints directly, construct workflow JSON, or access the MindReflections database/files.
- Keep existing PictureMobver project layering and Native AOT constraints. Client DTO serialization must use source-generated metadata.
- No reflection-based plugin loading. The client is a normal compile-time dependency; the daemon is a separately installed process.

## Character Studio API surface

Extend the typed client and host API with explicit character operations. Proposed endpoints (versioned under `/v1`):

| Method | Path | Purpose |
|---|---|---|
| POST | `character-analyses` | submit source artifact and start character analysis (includes PictureMobver project correlation ID) |
| GET | `character-analyses/{operationId}` | retrieve analysis operation state and proposal reference |
| GET | `character-proposals/{proposalId}` | retrieve masks, semantic parts, confidence and reconstruction flags |
| POST | `character-operations` | start bounded layer/refinement/inpaint operation |
| GET | `character-operations/{operationId}` | query operation state |
| POST | `character-operations/{operationId}/cancel` | cancel a specific operation |




| GET | `artifacts/{sha}/preview` | obtain bounded preview bytes |
| GET | `events` | SSE progress and state notifications |

The client contract returns immutable operation snapshots, proposal metadata, artifact references and typed errors. It never returns absolute backend filesystem paths or ComfyUI prompt IDs as durable asset identity. PictureMobver accepts/rejects proposals and commits accepted artifacts into its own `.character` project; MindReflections stores the generation run and immutable artifacts, not the editor's authoritative project manifest.

## Selection and provenance

The existing selection-package integration remains:
- PictureMobver writes selected images and known provenance to the inbox.
- MindReflections imports and verifies hashes into its own artifact store.
- Existing tags are preserved as metadata; unknown provenance remains unknown.
- No direct SQLite access and no mutation of gallery download/tag/duplicate semantics.

For Character Studio, the editor may also upload the currently selected local image through the authenticated client. The daemon validates signature, dimensions (maximum 10,000 × 10,000), size and hash before importing it into its artifact store.

## Lifecycle and failure behaviour

- PictureMobver starts `mref-host` on demand using a launcher/health handshake, or attaches to an existing per-user instance.
- The daemon binds to loopback only, uses a per-user bearer token and validates Host/Origin.
- If the daemon is unavailable, the editor keeps local UI responsive and offers retry/setup instructions.
- If the client disconnects, it reconnects and reloads authoritative project/operation state; SSE is notification-only.
- Cancellation is operation-scoped. It must not interrupt another user's or unrelated queued operation.
- GPU ownership and queueing remain in the daemon, never in the Avalonia UI.
- The user explicitly starts camera access; no camera is activated by opening a project.

## Build and CI

- PictureMobver's existing solution references only the typed client/contracts package/project and Bridge as approved by the integration work package.
- MindReflections remains a separate solution and build.
- Changes to shared contracts run both solution test suites and PictureMobver Native AOT publish.
- Golden selection packages continue to be tested by both producer and consumer.

## Rejected options

| Option | Reason |
|---|---|
| Separate MindReflections desktop editor | User selected an editor embedded in PictureMobver; a second app duplicates navigation and interaction. |
| Compile ComfyUI/Python/AI stack into PictureMobver | breaks Native AOT, bloats app and couples release/runtime dependencies. |
| PictureMobver references MindReflections Core/Infrastructure | cross-project coupling and conflicting ownership. |
| Direct ComfyUI HTTP calls from editor | leaks workflow/backend details into UI and bypasses scheduler/artifact store. |
| Read MindReflections SQLite from PictureMobver | database schema is private implementation, not an integration contract. |
| Runtime UI plugin loading | incompatible with Native AOT deployment. |

## Work order

1. Stabilize Mref Core contracts, persistence, scheduler and daemon/client.
2. Implement the headless character pipeline and character API contracts/endpoints.
3. Add the embedded Character Studio feature to PictureMobver using the typed client.
4. Keep local editor-only manipulation (selection, layer ordering, visibility, opacity, canvas zoom/pan) responsive; persist through explicit client commands.
5. Verify the complete flow with a fake backend in CI, then a manual local ComfyUI/GPU smoke test.
