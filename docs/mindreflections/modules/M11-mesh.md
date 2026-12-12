# M11. Mesh pipeline and Blender worker
**Path:** `MindReflections.Application/Pipelines/Mesh`, `python/mref_blender`, `recipes/prop.standard.recipe.json` · **Depends on:** M05–M07, M14

## Flow
`analyze → image.generate (3/4 view, flat light, plain background) → gate → image.matte → mesh.generate → mesh.process → mesh.render → qa.mesh → gate → release.build`

## Matting
BiRefNet. Do not pull in RMBG-2.0 (non-commercial).

## Mesh generation
TRELLIS.2 via ComfyUI core nodes (0.34.0 or later), 512 first, 1024 only if the spike shows it fits 12 GB / 32 GB. Alternatives registered as separate workflows: Pixal3D, TripoSR. Read the DINOv3 licence.

## Blender job
```json
{ "input": "raw.glb", "heightMeters": 1.0, "targetTriangles": 12000, "lods": [1.0, 0.5, 0.2],
  "textureSize": 1024, "pivot": "bottom-center", "collider": "convex", "outDir": "out" }
```
Steps: clean → recalc normals → scale to `heightMeters` (cannot be inferred from an image) → decimate → UV unwrap → bake basecolor, normal, ORM from the high-poly → pivot → LODs → collider → export glTF → optional FBX. `result.json` lists files and statistics. Scripts using `bpy` follow GPL-compatible terms.

## QA
Triangle budget, non-manifold edges and holes, UV overlap, texel density, bounds, pivot, glTF validator.

## Known limit
Unseen sides are invented by the model. Good for props, not for hero characters without an artist.

## Acceptance
Worker tests on a committed test mesh without AI; 10 reference props on GPU with at least 7 passing QA (human judgement recorded).

## Work packages
- **WP11-01** (M5, L): Blender worker on test mesh. Done when: worker tests, glTF valid. Depends on: WP02-02.
- **WP11-02** (M5, L): Prop pipeline and mesh QA. Done when: 7 of 10 props pass. Depends on: WP11-01, WP07-02, WP05-01, WP14-01, WP00-03.
