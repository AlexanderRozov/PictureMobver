# Models (as researched on 2026-12-12)

Nothing here has been run on the target machine. Re-read every licence and use policy (including limits on adult content) at the source before shipping; several facts come from secondary pages.

| Task | Primary | Alternative | Licence |
|---|---|---|---|
| Image generation and edit | FLUX.2 [klein] 4B | Z-Image-Turbo | Apache 2.0 |
| Heavy reference editing | Qwen-Image-Edit-2511 (GGUF, offload) | — | Apache 2.0 |
| Matting | BiRefNet | colour key | MIT |
| Image to 3D | TRELLIS.2 | Pixal3D, TripoSR | TRELLIS.2 and TripoSR MIT; check Pixal3D; DINOv3 has its own |
| Video | Wan 2.2 TI2V-5B | Wan 2.2 14B GGUF | Apache 2.0 |
| Maps | deterministic C++ | Marigold | per model (IID Appearance: OpenRAIL++-M) |
| Embeddings | DINOv2 ONNX | — | Apache 2.0 |

## Not in default presets
| Model | Reason |
|---|---|
| Tencent Hunyuan3D / HunyuanVideo | licence excludes the EU, UK and South Korea |
| FLUX.2 klein 9B, Qwen-Image 2.1 | non-commercial or research licence |
| RMBG-2.0 | CC BY-NC |
| nvdiffrast / nvdiffrec | non-commercial terms |
| Ubisoft CHORD | research only |
| LTX-2.x | optional; revenue-capped community licence |

## Sources
- https://comfy.org/pixal3d-trellis2/
- https://github.com/sakalond/StableGen/wiki/TRELLIS.2-mesh-generation
- https://github.com/black-forest-labs/flux2/wiki
- https://www.tutorial3d.it/en/ai-artificial-intelligence/comfyui-image-models-guide/
- https://www.tutorial3d.it/en/ai-artificial-intelligence/comfyui-video-models/
- https://github.com/ubisoft/ubisoft-laforge-chord
- https://huggingface.co/prs-eth/marigold-iid-appearance-v1-1
- https://devblogs.microsoft.com/dotnet/announcing-v20-of-the-official-mcp-csharp-sdk/
- https://github.com/JaySpiffy/GameAssetStudio (MIT; reference for profiles, VRAM exclusion, sprite QA, idempotent export)
