# M08. Environment setup and model registry
**Path:** `python/mref_setup`, `mref.ps1`, `mref.sh`, `policy/models.json` · **Depends on:** none (schema shared with M01)

## Commands
`doctor`, `install`, `models list|plan|pull|verify|remove`, `bench --profile p12`, `repair`, `update`, `uninstall`. All support `--json`.

## Behaviour
- `mref.ps1`/`.sh` only bootstrap `uv` and run `python -m mref_setup`.
- Pinned Python 3.12, ComfyUI commit, custom-node commits, Blender and ffmpeg builds; hashes verified. Check redistribution licences (ComfyUI and Blender are GPL; ffmpeg depends on the build).
- Updates install beside the old runtime, run smoke checks, then switch; rollback keeps the previous one.
- `doctor`: NVIDIA GPU, driver, VRAM, RAM, disk, pagefile, long paths, port availability.
- Downloads resume and verify SHA-256. Only `safetensors`, `gguf`, `onnx`.

## Registry entry
```json
{ "key": "wan22-ti2v-5b", "task": "video", "files": [ {"url": "", "sha256": "", "size": 0, "target": "diffusion_models"} ],
  "license": "Apache-2.0", "licenseUrl": "", "usagePolicyUrl": "", "commercialUse": true,
  "territoryExclusions": [], "minVramMb": 8000 }
```
URLs and hashes are filled from official sources, never guessed. Users may register local model files (licence `Unknown`, which the region and licence rules report).

Presets: `core`, `3d`, `motion`, `full`. Default presets contain only models without territory exclusions.

## Acceptance
Clean Windows 11 machine: `install` then `models pull --preset core` succeeds; rerun is a no-op; corrupted file is detected and re-fetched; `doctor` explains each failure with a fix.

## Work packages
- **WP08-01** (M2, M): Doctor, installer, pinned runtime. Done when: clean-machine install log. Depends on: WP01-01.
- **WP08-02** (M2, M): Model registry, pull, verify, presets. Done when: corruption and resume tests. Depends on: WP08-01.
- **WP08-03** (M8, M): Repair, update, rollback, uninstall. Done when: M08 acceptance. Depends on: WP08-02.
