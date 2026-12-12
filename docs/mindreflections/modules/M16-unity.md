# M16. Unity export
**Path:** `MindReflections.Export.Unity`, `integrations/unity/com.picturemobver.mindreflections` · **Depends on:** M15

## Exporter
`PlanAsync` writes nothing. `ApplyAsync` copies the package to `Assets/MindReflections/Inbox/<name>` and updates `.mref-lock.json`. A target file whose hash differs from the lock is a `conflict` and needs `Overwrite`.

## UPM package
Importer creates materials for the active pipeline, prefabs, `LODGroup`, colliders, sprites with pivot and borders, `AnimationClip`, `VideoClip`. GUIDs derived from `assetKey` so updates keep references.

| Map | URP | HDRP |
|---|---|---|
| metallic/roughness | metallic R, smoothness A = 1 − roughness | mask map: R metallic, G AO, B detail, A smoothness |
| AO | separate | in mask map |
| normal | OpenGL Y+ as stored | same |

Mesh import: `com.unity.cloud.gltfast` or FBX from M11. Decide by test and record an ADR. The owner supplies the Unity version and render pipeline before this WP.

## Acceptance
Engine test: golden packages import with no console errors; reimport of v2 keeps scene references.

## Work packages
- **WP16-01** (M3, M): Unity exporter and importer for materials. Done when: engine test passes. Depends on: WP15-01.
- **WP16-02** (M5, M): Unity mesh, LOD, collider import. Done when: engine test. Depends on: WP11-02, WP16-01, WP15-01.
- **WP16-03** (M7, M): Unity sprites, clips, video. Done when: engine test. Depends on: WP16-02, WP12-02, WP13-02.
