# M10. Material pipeline
**Path:** `MindReflections.Application/Pipelines/Material`, `recipes/material.standard.recipe.json` · **Depends on:** M05, M06, M07, M09, M14

## Flow
`analyze → image.generate (albedo 1024², tileable, 4 candidates) → gate → seam fix → delight → height/normal → roughness/metallic/AO → optional 2K upscale → qa.material → preview → gate → release.build`

## Behaviour
- Tileability: circular padding where the model supports it; otherwise offset-and-inpaint. Spike decides.
- Map providers behind `IMaterialEstimator`:
  - `deterministic` (required, no AI): height from multi-scale luminance, normal and AO via `pm_native`, constant or mask-based roughness and metallic.
  - `marigold` (optional): depth/normals/intrinsics. Its appearance model was trained on indoor scenes, so compare quality before making it default.
- User parameters: normal strength, roughness base and range, metallic value or mask.
- All maps are processed with wrap-around.

## Outputs
`basecolor`, `normal`, `roughness`, `metallic`, `ao`, `height`, preview renders (sphere and 4×4 tile).

## QA
Seam score of every map below threshold; unit-length normals; albedo range; visible repetition (warning).

## Acceptance
Runs fully with the fake backend and the deterministic estimator; on GPU produces a 1K set from a 35-image set; maps import into Unity without manual fixes.

## Work packages
- **WP10-01** (M3, L): Material stages with deterministic estimator. Done when: fake-backend end-to-end. Depends on: WP05-01, WP06-02, WP09-01, WP14-01, WP15-01.
- **WP10-02** (M3, M): Material on GPU, optional Marigold. Done when: 1K set from 35 images. Depends on: WP10-01, WP07-02, WP00-05.
