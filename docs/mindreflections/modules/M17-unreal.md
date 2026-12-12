# M17. Unreal export
**Path:** `MindReflections.Export.Unreal`, `integrations/unreal/PictureMobverMindReflections` · **Depends on:** M15

Same plan/apply/lock contract as M16. Inbox: `<Project>/MindReflectionsInbox` (outside `Content`), imported by an editor script.

## Import
- glTF via Interchange (it converts axes and units; verify with a 1 m test cube).
- Normal maps: canonical is OpenGL Y+, Unreal expects DirectX. Flip green **exactly once**, verified by a lit test asset (the importer may already do it).
- ORM texture linear, no sRGB.
- Master materials `M_PM_Opaque`, `M_PM_Masked`, `M_PM_Flipbook`; instances `MI_`, meshes `SM_`, textures `T_`, under `/Game/MindReflections/<Project>/<Asset>`.
- LODs, simple collision, Paper2D flipbooks or SubUV, Media Source for video.
- Modes: button in editor, headless command for CI.

## Acceptance
Golden packages import; 1 m cube is 100 units; lighting direction on the normal test is correct; reimport updates in place.

## Work packages
- **WP17-01** (M6, L): Unreal exporter and plugin. Done when: M17 acceptance. Depends on: WP15-01, WP11-02.
- **WP17-02** (M7, M): Unreal flipbooks and media. Done when: engine test. Depends on: WP17-01, WP12-02, WP13-02.
