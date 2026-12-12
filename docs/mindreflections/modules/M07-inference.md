# M07. Inference backend (ComfyUI)
**Path:** `MindReflections.Infrastructure/Comfy`, `recipes/workflows`, `python/comfy_nodes/mref_nodes` · **Depends on:** M01, M02, M08 (paths)

## Purpose
Implement `IInferenceBackend` against a managed local ComfyUI. Keep a `FakeInferenceBackend` for tests.

## Behaviour
- Start on demand with `127.0.0.1`, no API/partner nodes, offline; capture stdout/stderr to logs; stop after 300 s idle or on release-GPU.
- Submit via the HTTP prompt endpoint, follow progress over its WebSocket, fetch outputs, import into the artifact store. Verify endpoint shapes on the pinned commit and record fixtures.
- `UnloadAsync` frees models; if memory is not returned, restart the process.

## Workflow manifest
Each API-format workflow `x.api.json` has `x.manifest.json`:
```json
{ "id": "flux2-klein-t2i", "modelKeys": ["flux2-klein-4b"],
  "bindings": { "prompt": {"node": "6", "input": "text"}, "seed": {"node": "25", "input": "seed"} },
  "maxReferences": 4, "outputs": ["images"], "requiredNodeClasses": [] }
```
Node ids and names above are illustrative; export the real ones from the installed version. Only declared bindings can be set. Arbitrary workflows cannot be submitted through any API.

At start, check `requiredNodeClasses` against the server's node list; a mismatch disables that workflow with a clear message.

## Errors
Map out-of-memory messages to `OUT_OF_MEMORY`, missing files to `MODEL_MISSING`, process death to `BACKEND_UNAVAILABLE` (retryable).

## Acceptance
Fake-server tests for progress, failure, cancel and restart; one GPU smoke test per shipped workflow; undeclared binding rejected.

## Work packages
- **WP07-01** (M3, L): ComfyUI process and protocol, fake server. Done when: fake-server tests. Depends on: WP02-02, WP08-01.
- **WP07-02** (M3, M): Workflow manifests and image stages. Done when: one GPU smoke per workflow. Depends on: WP07-01, WP08-02, WP00-02.
