# M06. Recipes, scheduler and GPU lease
**Path:** `MindReflections.Application/Recipes`, `/Scheduling`, `recipes/` · **Depends on:** M01–M03

## Purpose
Load recipes, expand runs into stages, execute them reliably on one 12 GB GPU.

## Recipe format
JSON with a published JSON Schema. Validation: unique node ids, acyclic, known stage types, typed parameters, `${inputs.name}` substitution only (no expressions). The recipe text is copied into the run.

## Built-in stage types
`reference.analyze`, `image.generate`, `image.matte`, `material.maps`, `mesh.generate`, `mesh.process`, `mesh.render`, `sprite.process`, `video.generate`, `video.frames`, `qa.*`, `gate.human`, `release.build`.

## Scheduler
- Persistent queue from `stage_execution`; ready when all `After` nodes succeeded.
- One exclusive GPU lease. CPU stages: up to 4 in parallel.
- Among ready GPU stages prefer the loaded model, but no stage waits more than 3 batches.
- Admission: free VRAM and RAM (NVML, OS) must cover the estimate; otherwise call `UnloadAsync` and re-check.
- Budget for `p12`: about 10.5 GB VRAM usable by a stage, 18 GB RAM for ComfyUI, Blender only after unload. These are starting hypotheses; observed peaks stored per stage type replace them.
- OOM ladder, declared per stage: tiled decode → smaller quantisation → lower resolution → `OUT_OF_MEMORY`. Each step is listed in `Degradations`.
- Retries: 2 for retryable errors with backoff. Cache hit → `Skipped` with reused outputs.
- Cancel: signal token, cancel backend ticket, delete work directory.
- Pause and "release GPU" commands.

## Human gate
`gate.human` sets `WaitingForHuman` and releases the lease. `ResolveGate(runId, nodeId, chosenArtifacts | reject, actor)`. A project may permit MCP resolution for non-explicit runs only.

## Acceptance
With fake stages: restart mid-run resumes without repeating committed stages; two GPU stages never overlap (stress test); cancel under 5 s; cycle and unknown type rejected with `VALIDATION_FAILED`.

## Work packages
- **WP06-01** (M1, M): Recipe loader, schema, validation. Done when: invalid recipes rejected. Depends on: WP01-02.
- **WP06-02** (M1, L): Scheduler, GPU lease, cache, recovery, fake stages. Done when: M06 acceptance. Depends on: WP02-02, WP03-01, WP06-01.
