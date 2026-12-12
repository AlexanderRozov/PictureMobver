# M18. glTF export and custom-engine SDK
**Path:** `MindReflections.Export.Gltf`, `integrations/engine-sdk` · **Depends on:** M15; M09 for KTX2

## Deliverables
- Plain exporter (folder or zip), optional KTX2 (BC7/BC5 or Basis) and `KHR_texture_basisu`.
- C# reader without MindReflections dependencies.
- C header `pmasset.h` and C++ sample loader (cgltf plus image library), licences recorded.
- JSON Schema and golden package corpus used by M16 and M17 as well.

## Note
The custom engine's axes, units, shading model and texture formats are unknown. Add an `ExportProfile` (axis flip, scale, normal convention, packing) instead of hard-coding.

## Acceptance
C# and C++ readers load every golden package; glTF validator reports no errors.

## Work packages
- **WP18-01** (M6, M): glTF export, ExportProfile, golden corpus. Done when: validator clean. Depends on: WP15-01.
- **WP18-02** (M6, M): C# and C++ readers, KTX2. Done when: readers load corpus. Depends on: WP18-01, WP09-02.
