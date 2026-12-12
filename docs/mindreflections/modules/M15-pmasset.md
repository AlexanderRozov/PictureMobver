# M15. PMAsset packaging and releases
**Path:** `MindReflections.Application/Releases`, `integrations/engine-sdk/schema` · **Depends on:** M02, M03, M14

## Package
```
<name>.pmasset/
  pmasset.json  provenance.json  CREDITS.md
  mesh/ textures/ frames/ video/ preview/
```
## Manifest (`pmasset/1`)
```json
{ "schema": "pmasset/1", "id": "", "assetKey": "", "name": "crate_wood_01", "version": 1,
  "kind": "mesh", "contentRating": "general", "aiGenerated": true,
  "conventions": { "space": "gltf", "upAxis": "Y", "unit": "meter", "normalMap": "opengl_y+", "packing": "orm",
                   "colorSpace": { "basecolor": "srgb", "normal": "linear", "orm": "linear" } },
  "materials": [], "mesh": null, "sprite": null, "clips": [],
  "files": [ { "path": "", "sha256": "" } ] }
```
Publish a JSON Schema defining `materials`, `mesh {lods, collider, boundsMeters}`, `sprite {pivot, sliceBorders, atlas}`, `clips {name, fps, loop, frames, events}`. Readers ignore unknown fields; breaking changes bump the schema.

## Provenance
Recipe and version, parameters, prompts, seeds, models with hashes and licences, runtime versions, references with authors and licences, policy findings, QA summary and overrides, approver. No absolute paths, no secrets.

## Behaviour
`ApplyAsync` of every exporter also writes `AI_DISCLOSURE.md` (asset counts by kind, rating and model) from a generator owned by this module.

Build in `tmp/`, validate against the schema, run policy at `Release`, move atomically, store `AssetRelease`. A new acceptance of the same `assetKey` increments `version`. PNG metadata and glTF `asset.extras` carry the AI-generated marker. C2PA is a future extension.

## Acceptance
Golden manifests per kind validate; tampered file fails hash verification; releases are immutable.

## Work packages
- **WP15-01** (M3, M): PMAsset builder, schema, provenance, disclosure draft. Done when: golden manifests. Depends on: WP02-02, WP03-01, WP14-01.
