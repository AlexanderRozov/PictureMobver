# Codex Developer Handoff — PictureMobver C#

> Repository: `AlexanderRozov/PictureMobver`  
> Language/runtime: C# / .NET 10  
> Desktop UI: Avalonia  
> Current working branch for the X WebView2 work: `feature/x-webview2-gallery`

This document is the entry point for a developer or Codex session. Read it before changing code. Treat the source tree, project files and tests as authoritative; update this document when architecture or workflows change.

## 1. Product purpose

PictureMobver is a desktop image gallery and downloader. It combines local-folder browsing, remote Booru-style galleries, persistent downloads, image viewing, duplicate detection, retouching and compression. The C# application is the reference implementation for many workflows, while the Rust repository is intended to converge feature-for-feature.

Do not assume a feature in Rust exists in C#, or vice versa. Verify both repositories independently.

## 2. Solution structure

The solution is organized into projects/layers:

- `PictureMobver.Core` — domain models and contracts; no Avalonia, SkiaSharp, HTTP or OS UI dependencies.
- `PictureMobver.Application` — use cases, provider registry and orchestration.
- `PictureMobver.Infrastructure` — HTTP/source providers, persistence, download queue/transfer, codecs, caches and filesystem behavior.
- `PictureMobver.App` — Avalonia presentation, windows, controls and composition root.

Important current files (verify exact paths before editing):
- `src/PictureMobver.App/MainWindow.axaml.cs` and `MainWindow.axaml` — primary window and gallery orchestration.
- `src/PictureMobver.App/GalleryImageViewerWindow.cs` — full-size gallery viewer.
- `src/PictureMobver.App/Features/` — feature-oriented UI areas such as Retouch and Compression.
- `src/PictureMobver.Infrastructure/Sources/` — remote provider adapters.
- `src/PictureMobver.Infrastructure/Downloads/` — queue and transfer pipeline.
- `src/PictureMobver.Infrastructure/Imaging/` — image codecs and transformations.
- `src/PictureMobver.Core/Models/` and contracts — domain types.
- `tests/` — automated tests; inspect the solution for exact project names.

## 3. Dependency rules

Keep dependencies flowing inward:

```
Avalonia Presentation -> Application -> Core
                     -> Infrastructure -> Core
```

- Core must not reference Avalonia, SkiaSharp, HTTP clients or platform APIs.
- Infrastructure owns network, filesystem, persistence and image codec implementations.
- Application coordinates workflows and provider selection.
- App owns windows, controls, user interaction and UI state.
- Do not put HTML parsing, HTTP retries or database logic in a Window class.

## 4. Build, test and quality gates

Use the solution root:

```powershell
dotnet restore
dotnet build --no-restore
dotnet test --no-build
```

The project targets .NET 10. Use the SDK/runtime version pinned or expected by the repository CI. If a change is Windows-specific, build and test on Windows. Do not claim a command passed unless it was actually run.

## 5. Gallery providers

Provider contracts live in Core/Application; concrete site adapters live in Infrastructure.

Rules:
- Validate scheme and host before opening remote media.
- Keep provider IDs stable and lowercase.
- Treat unexpected remote HTML/JSON as a recoverable provider error; do not crash the app.
- Avoid broad regexes that silently match unrelated attributes.
- Keep site-specific pagination, rate limits, authentication and original-media resolution inside the provider.
- Preserve existing provider behavior; do not modify a source the user explicitly asked to leave untouched without a direct request.

## 6. Download subsystem

The gallery download queue is persistent and provider-neutral. Provider adapters resolve source-specific media; the shared transfer service owns scheduling, safe writes, retries/resume and integrity.

Invariants:
- Keep partial files and checkpoints recoverable.
- Validate resumed responses before appending.
- Distinguish permanent missing media from transient network errors.
- Bound concurrency, memory and caches.
- Do not block the UI thread with HTTP, disk IO or decoding.
- Do not couple downloading to whether a thumbnail is currently visible.
- Keep completed originals separate from disposable preview caches.

Read the download/media pipeline section in `docs/Architecture.md` before changing the transfer engine.

## 7. Image viewer, Save and Crop

The full-size viewer is `src/PictureMobver.App/GalleryImageViewerWindow.cs`.

Important behavior:
- The viewer loads the original into memory and decodes a display bitmap.
- Preserve the original encoded byte buffer for Save; never issue another HTTP request just to save the image.
- Provide two save paths: save to the configured destination folder and Save As to a user-selected folder/file.
- Format controls should make the selected output format explicit (PNG/JPEG/WebP).
- Default export dimensions must be the original pixel dimensions. Zoom/Fit is presentation-only.
- Crop coordinates must map the displayed selection rectangle back to source pixel coordinates, accounting for zoom, scroll position and image letterboxing.
- Crop must not mutate the original image or gallery item; it produces an export result.
- Use SkiaSharp (already referenced by Infrastructure) for explicit PNG/JPEG/WebP encoding and pixel cropping where appropriate. Keep codec work off the UI thread.
- Preserve animated originals when saving unchanged. If crop or conversion cannot preserve animation, clearly apply it to the current frame and state this in UI.
- Dispose bitmaps, streams, cancellation tokens and timers deterministically.

## 7A. Page-backed gallery providers and sequential viewer loading

A gallery result does not always contain a direct image URL. Keep these concepts separate:
- gallery/container page URL (GalleryPost.FileUrl);
- preview URL;
- actual image bytes displayed by the full-size viewer.

IGallerySourceProvider inherits the required IViewerMediaProvider contract. Every source must implement viewer-media count and indexed read; single-image sources report one item and accept only index zero, while page-backed sources resolve indices themselves. E-Hentai resolves gallery page -> /s/... image page -> actual image URL -> bounded stream. The viewer must not try to decode gallery HTML as an image. Full-gallery archive/download and opening/saving one image are separate workflows.

Sequential loading must serialize: open current item -> await complete full-size bytes and decode -> display -> save the viewer's exact encoded bytes or convert them -> advance. Never advance because a thumbnail arrived or because a request was merely queued. Pause keeps the current item; Stop cancels the current request and prevents more advances. The sequential workflow must not consume or alter ordinary download slots.



E-Hentai archive download details (keep these invariants):
- The persistent queue contains one durable item per gallery, not one item per image. The provider streams gallery-list pages and downloads each image sequentially; it must not first allocate a List of every image-page URL.
- The image directory contains only numbered image files. The checkpoint manifest is a sibling file beside the directory (e-hentai_<gallery-id>.manifest.json), never inside the returned image directory, because callers and tests treat that directory as media-only.
- Completed numbered files are verified and skipped on retry. Each current image is written to a .part file and atomically renamed only after a non-empty successful transfer. A cancelled .part is removed and that one image restarts; completed images are not fetched again.
- The manifest is atomically replaced after each image and records gallery identity, expected count when available, processed index, current listing page and completion. The SQLite queue row returns to Pending on cancellation or process recovery and resumes from completed files.
- Queue pause must be checked between images and during chunked media reads. A cancelled archive returns to Pending, not Failed. Never hold a gallery worker slot while sleeping for rate-limit backoff.
- Sequential viewer mode opens one indexed /s/ image page at a time through provider.OpenViewerReadAsync(post, mediaIndex); it does not create one queue item per page or prefetch all image bytes. It saves a distinct numbered output for each page and then advances to the next gallery.
- Real gallery counts come from the metadata `Length: N pages` row or the thumbnail summary `Showing … of N images`. Thumbnail listings paginate through the `ptt` pager's right-arrow link, which has no `id="unext"`; `unext` is the search-results cursor. Parsing only synthetic `>N pages<` markup or only `unext` truncates large galleries. A null viewer count means unknown, not one image: the viewer probes the next index and only advances to the next gallery when the provider reports that the index does not exist.

Multi-image containers need one further provider capability before broad rollout: enumerate stable viewer media items from a gallery/project (for example, each E-Hentai /s/ page), then resolve each item to its current media URL only when it is opened. H@H direct image URLs are temporary and must not be persisted as item identity. Keep archive retrieval, page enumeration, and per-image media reads separate. The current E-Hentai viewer enumerates indexed `/s/` image pages across the gallery pager; thumbnails that link to the multi-page viewer (`/mpv/`) are not supported.

Target cross-site model: GalleryPost (search result/container) -> provider EnumerateViewerMedia(post) -> stable GalleryMediaItem list -> provider OpenViewerMedia(item) -> encoded bytes -> shared viewer/save pipeline. A booru post normally returns one media item; a portfolio project may return multiple attachments; a gallery host may return hundreds or thousands of pages. Enumeration must be bounded and streamed/batched, never materialize all full-size images in memory.
Future page-backed sources (ArtStation and other portfolio/gallery sites) use this same provider contract; the viewer remains provider-agnostic. Use documented/authorized APIs or explicit user-provided exports. ArtStation's current Terms restrict scraping/automated collection except where expressly permitted; do not bypass access controls, login gates, or rate limits. Authentication/session handling must remain separate from media URL resolution and must use a supported, user-authorized mechanism.

Keep source files below 1,000 lines where practical. Split by responsibility rather than growing a single window/provider file. MainWindow is a partial class split into feature files; keep provider implementations in dedicated files and separate gallery search, viewer, and queue behavior.
## 8. X WebView2 collector

The X collector is a separate workflow from ordinary gallery providers. It uses WebView2 on Windows and sends captured post batches to the app through IPC.

Expected behavior:
- Discover posts from the rendered timeline; continue until the timeline stops yielding new posts, not merely until a displayed post count is reached.
- Process batches (default 10 posts): collect a batch, enqueue/download all eligible media in that batch, then continue.
- Posts without images count toward the batch size.
- Multiple images in one post are all eligible.
- Quoted posts follow the explicit include-quoted setting.
- Exclude avatars, banners and unrelated profile images.
- Keep post count, posts-with-images, image count and queue/download counts distinct.
- A failed/unavailable image must not permanently block the next batch.
- The destination folder must be visible and validated before starting.

Diagnostic log:
- `%APPDATA%\\PictureMobver\\x-collection.log` (same application-data folder as the database).
- Never log cookies, auth tokens, post text or private media URLs.
- Trace IPC -> parsed posts -> extracted media -> queue enqueue -> worker -> saved file.

## 9. Performance and reliability rules

- Use async IO and cancellation tokens for long-running work.
- Keep channels/queues bounded and define backpressure.
- Avoid unbounded collections of decoded full-size images.
- Keep decoding/network work off the UI thread.
- Use generation/request IDs to ignore stale async results.
- Dispose all streams, bitmaps and timers.
- Preserve resume behavior and avoid broad retries that slow large downloads.

## 10. Git and collaboration rules

- Work on the explicitly selected feature branch. Current X work branch: `feature/x-webview2-gallery`.
- Do not push changes to `main` unless the user explicitly asks.
- Do not delete old branches without explicit permission.
- Keep commits focused and descriptive.
- Do not introduce unrelated gallery sources or broad refactors while fixing a focused bug.
- Before editing, inspect current branch files and their latest SHA; do not base edits on stale copies.
- After editing, inspect the diff, run build/tests and report exact commit IDs and CI status.

## 11. Current known work / open issues

- X WebView2 collector and batch downloader are under active development; verify end-to-end downloads rather than treating successful scrolling as success.
- Viewer Save retains the loaded encoded bytes, supports the configured gallery destination and Save As, and offers Original/PNG/JPEG/WebP for non-animated images. Animated GIF/WebP originals are preserved without re-encoding. Crop is intentionally deferred.
- Sequential gallery loading serializes full-size viewer loading, save/conversion, and advance. Page-backed providers resolve their image page through OpenViewerReadAsync; E-Hentai must not expose gallery HTML to the image decoder. Verify with real galleries and failure cases.
- Rust and C# implementations should remain functionally aligned, but use idiomatic APIs for each stack.
- Keep this list current as work is completed. Do not state that a feature is complete based only on UI controls being present. Recent modularization keeps MainWindow and provider files below 1,000 lines; preserve that limit when adding features.

## 12. Codex task protocol

For every task:
1. Read this file and the relevant architecture document.
2. Confirm the current branch and working-tree/remote state.
3. Identify the owning layer before changing code.
4. Make the smallest coherent change; preserve existing behavior.
5. Add/update tests for parsing, transformations, state transitions or persistence.
6. Run restore/build/test and any targeted checks.
7. Inspect the final diff for accidental unrelated edits.
8. Report what changed, what was tested, what remains unverified, and the exact branch/commit.
