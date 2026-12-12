# M09. Native library `pm_native`
**Path:** `native/pm_native`, bindings in `MindReflections.Infrastructure/Native` · **Depends on:** none

## Interface
```c
typedef struct { const uint8_t* data; int32_t width, height, channels, stride; } pm_image_view;
typedef int32_t pm_status;   /* 0 ok, negative error */
uint32_t  pm_abi_version(void);
pm_status pm_seam_score(pm_image_view img, float* out_h, float* out_v);
pm_status pm_normal_from_height(pm_image_view h, float strength, int32_t wrap, uint8_t* out_rgb);
pm_status pm_ao_from_height(pm_image_view h, int32_t radius, int32_t wrap, uint8_t* out_gray);
pm_status pm_pack_orm(pm_image_view ao, pm_image_view rough, pm_image_view metal, uint8_t* out_rgb);
pm_status pm_alpha_bleed(uint8_t* rgba, int32_t w, int32_t h, int32_t radius);
pm_status pm_palette_oklab(pm_image_view img, int32_t count, uint8_t* out_rgb);
```
Mesh and KTX2 functions (meshoptimizer, xatlas, libktx) are a second work package.

## Rules
Thread-safe, no global state, validate sizes and overflow. Normals are OpenGL Y+. Record third-party licences. C# side checks `pm_abi_version` and reports `BACKEND_UNAVAILABLE` on mismatch.

## Acceptance
Golden images with tolerance on win-x64 and linux-x64; sanitiser run clean; a flat height map yields (128,128,255).

## Work packages
- **WP09-01** (M3, M): pm_native image functions and bindings. Done when: golden tests on two OSes. Depends on: WP01-01.
- **WP09-02** (M5, M): Mesh, UV, KTX2 functions. Done when: golden tests, licences recorded. Depends on: WP09-01.
