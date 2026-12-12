# M13. Motion pipeline
**Path:** `MindReflections.Application/Pipelines/Motion`, `recipes/motion.*.recipe.json` · **Depends on:** M05–M07, M09, M14

## Flow
`keyframe (generate or pick) → gate → video.generate → gate (trim) → video.frames → temporal matte → registration → loop search → resample → atlas | video encode → qa.motion → gate → release.build`

## Behaviour
- Wan 2.2 TI2V-5B; start at 480p, 2–5 s; 720p only after benchmarking. 14B GGUF is experimental on 32 GB RAM.
- Outputs: `SpriteAnimation` (frames, fps, loop, pivot, events) or `Video` (MP4/WebM).
- Registration uses one bounding box and pivot for the whole clip.
- Loop search minimises difference between candidate start and end frames; optional short cross-fade.
- VFX preset: black background with additive blending, no matte.
- ffmpeg as an external process.

## QA
Bounding-box jitter, alpha flicker, loop jump, colour and identity drift.

## Acceptance
Frame tooling tested on committed frame sequences; one looping animation plays in both engines.

## Work packages
- **WP13-01** (M7, M): Frame tooling, registration, loop, encode. Done when: frame sequence tests. Depends on: WP09-01, WP14-01, WP06-02.
- **WP13-02** (M7, L): Video generation and motion recipes. Done when: looping animation in both engines. Depends on: WP13-01, WP07-02, WP00-04.
