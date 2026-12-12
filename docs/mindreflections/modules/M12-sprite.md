# M12. Sprite pipeline
**Path:** `MindReflections.Application/Pipelines/Sprite`, `recipes/sprite.*.recipe.json` · **Depends on:** M05–M07, M09, M14; M11 for mesh rendering

## Flow
`analyze → image.generate → gate → matte → halo cleanup/alpha bleed → optional palette lock → optional pixel grid → pivot → atlas → qa.sprite → gate → release.build`

## Behaviour
- Presets: character, prop, icon, UI panel (9-slice borders editable).
- Pixel art: nearest-neighbour downscale to the target grid, OKLab palette mapping, no anti-aliased alpha.
- 4/8 directions: render an accepted mesh from M11 with fixed orthographic cameras; this gives consistent angles and normal maps.
- Atlas: MaxRects with padding and optional trimming; stores source size and offset.

## QA
Hard or soft alpha per preset, edge halos, clipping at borders, palette conformance, atlas overlap.

## Acceptance
Deterministic atlas for the same inputs; alpha and pivot survive Unity and Unreal import.

## Work packages
- **WP12-01** (M7, M): Sprite processing, atlas, QA. Done when: deterministic atlas tests. Depends on: WP09-01, WP14-01, WP06-02.
- **WP12-02** (M7, M): Sprite recipes and directional render. Done when: assets import in engine. Depends on: WP12-01, WP07-02, WP11-01.
