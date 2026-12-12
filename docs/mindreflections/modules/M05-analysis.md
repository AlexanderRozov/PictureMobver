# M05. Reference analysis (Style Brief)
**Path:** `MindReflections.Application/Analysis`, ONNX adapter in Infrastructure · **Depends on:** M02, M04; M09 optional

## Purpose
Models cannot take 40 references at once. Compress a frozen set into a `StyleBrief` and pick the few references each generation uses.

## Behaviour
1. Quality checks: resolution (< 512 px warns), blur (Laplacian variance).
2. Embeddings with a DINOv2 ONNX model on CPU (no GPU lease). Cache by image hash and model hash.
3. Deterministic k-means, k = 3..6 chosen by silhouette; mark outliers.
4. Palette: 8–16 colours clustered in OKLab (managed first, `pm_native` later).
5. `StylePrompt`: from the project style profile plus user-assigned tags. Automatic captioning is a later extension point `ICaptioner`.
6. `ReferenceSelector.Select(brief, role, max)`: user-pinned items first, then cluster representatives by weight. Deterministic for a given seed. `max` comes from the workflow manifest.

Output is an artifact `style-brief.json`, also exposed as recipe stage `reference.analyze`.

## Acceptance
Same set and seed give an identical brief; 40 images analysed in under 30 s on the target CPU (measure); without the ONNX model the stage still produces palette and a single cluster with a warning.

## Work packages
- **WP05-01** (M2, M): Style Brief and selector. Done when: M05 acceptance. Depends on: WP04-01, WP06-02.
