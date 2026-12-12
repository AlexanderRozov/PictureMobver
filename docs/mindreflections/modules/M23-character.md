# M23. Character understanding, layered decomposition and rigging
**Path:** `MindReflections.Application/Pipelines/Character`, `MindReflections.Core/Character`, ComfyUI workflows under `recipes/character.*` · **Depends on:** M01, M02, M05, M06, M07, M12, M14, M19

## Purpose
Extend the existing Sprite pipeline with a character-specific pipeline that transforms one flat reference image (or a small reference set) into a reviewed, editable 2D layer stack and a native rig/animation description. This is not a promise of perfect automatic reconstruction: hidden pixels and ambiguous anatomy must be marked for human review.

The editor lives in PictureMobver (M22). MindReflections owns the project/run state, analysis, workflow execution, immutable artifacts and validation. The editor uses the typed M19 client/API and never calls ComfyUI directly.

## Pipeline
`source.import → character.analyze → character.pose → character.segment → character.occlusion.propose → [character.inpaint] → character.layers.compose → qa.character → gate.human → character.rig.propose → gate.human → character.preview`

Generation is advisory. No generated mask, reconstructed pixel region, layer or rig is silently accepted into the working project.

## Analysis and semantic decomposition
- Preserve the original source as an immutable artifact.
- Produce a versioned `CharacterAnalysis` proposal: canvas, subject bounds, pose/keypoints, semantic parts, relationships/occlusion order, confidence, warnings and model/workflow provenance.
- Distinguish object-level embeddings (M05/DINOv2) from localization/segmentation. Embeddings may assist reference similarity/style clustering; they are not an anatomy detector or segmentation mask.
- Use dedicated pose/keypoint and segmentation models/workflows where available. Model keys, licenses, VRAM and node requirements must come from verified registry/workflow manifests; do not hardcode unverified model names.
- Semantic vocabulary is extensible. Initial suggested roles: back_hair, hair, bangs, head, face, neck, torso, upper_arm, forearm, hand, upper_leg, lower_leg, foot, eye, eyebrow, nose, mouth, ear, clothing, accessory, other.
- Each proposed part records mask artifact, optional extracted RGBA artifact, z-order/parent hints, confidence, source region and whether pixels are original, inferred or reconstructed.
- Allow user correction, split/merge, rename, role reassignment and ordering before acceptance.

## Occlusion reconstruction
- Segment/extract first; invoke inpainting only for pixels actually hidden by another part or missing from the source.
- Keep original and reconstructed regions distinguishable in metadata and review overlays.
- Never synthesize anatomy solely from an embedding or bounding box. Validate seams, alpha, shape continuity and identity consistency.
- A flat image does not contain enough information to recover every unseen surface. Report uncertainty and permit manual paint/mask correction.

## Layer composition and QA
- Produce independent RGBA layers with stable IDs, source hashes, semantic role, z-order, pivot, dimensions and provenance.
- Validate alpha edges/halos, canvas bounds, overlap/order consistency, missing pixels, duplicate masks, reconstructed-region bounds and decoded memory.
- Use M12 sprite processing for alpha cleanup, pivot and atlas utilities where their contracts fit; do not fork those algorithms.
- QA reports must retain warnings and confidence values, not just pass/fail.

## Rig and animation
- Rig schema: hierarchical bones, normalized pivots, mesh vertices/triangles, weights, deformers, named parameters, expressions and physics settings.
- Initial rig proposal can use detected pose/keypoints and semantic layer bounds. All generated joints/weights remain editable.
- Native runtime supports 2D mesh deformation, Bézier FFD, forward kinematics, parameter-driven eye gaze/blink/mouth and bounded spring physics.
- Keep runtime deterministic for a fixed timestep and input. No Live2D Cubism binary compatibility claim.
- M13 motion utilities can later supply temporal matte/registration/loop QA; they do not replace the rig runtime.

## Contracts and persistence
Add Character-specific versioned contracts without mutating frozen shared contracts in `03-contracts.md` without an ADR:
- `CharacterAnalysisRequest`, `CharacterPartProposal`, `CharacterLayerArtifact`, `CharacterAnalysisProposal`
- `CharacterRig`, `CharacterBone`, `CharacterMesh`, `CharacterExpression`, `CharacterParameter`
- `CharacterOperationRequest`, `CharacterOperationSnapshot`
All generated images/masks/meshes are ArtifactRefs. The authoritative editable `.character` manifest, canvas, local layer ordering and rig/animation document belong to PictureMobver Core/Infrastructure, not the MindReflections database. Never persist ComfyUI prompt IDs or absolute machine paths as asset identity.

## Acceptance
- Fixture tests prove deterministic mapping and validation for fixed inputs/workflow versions.
- Fake inference backend tests cover success, missing models/nodes, cancellation, timeout, malformed/oversized outputs and failed reconstruction.
- Proposal clearly differentiates extracted, inferred and reconstructed pixels.
- Invalid masks, inconsistent dimensions and out-of-bounds meshes are rejected.
- Human acceptance is required before final layer/rig commit.
- At least one manual GPU smoke test validates the installed workflow and documents VRAM/time on target hardware; do not mark it verified without running it.

## Work packages
- **WP23-01**: Character domain/proposal contracts and schema.
- **WP23-02**: Analysis, pose and segmentation stage adapters/workflow manifests.
- **WP23-03**: Occlusion/inpainting, layer composition and QA.
- **WP23-04**: Rig proposal, editable mesh/deformation and deterministic runtime.
- **WP23-05**: Character endpoints, client DTOs and integration tests.
