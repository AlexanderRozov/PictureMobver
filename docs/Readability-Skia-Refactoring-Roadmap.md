# Readability and Architecture Refactoring Roadmap

## Baseline

- Base branch: `main`
- Baseline commit: `2a85a141a8da79ea07f3631da1d03590de210845`
- Working branch for the current continuation: `refactor/provider-contract`
- Target runtime: .NET 10, Avalonia 12, SkiaSharp 4.159
- This is an incremental refactoring plan. Existing user-visible behavior and persisted data formats must remain compatible unless a migration is explicitly designed and tested.

## Goals

1. Make the code easy to read before making it more abstract.
2. Keep dependencies flowing inward and keep the composition root as the only place that knows concrete adapters.
3. Make each feature understandable in a small number of focused files.
4. Make adding a gallery provider, image operation, or local-library capability a local change rather than a cross-cutting edit.
5. Use SkiaSharp for bounded decoding, transforms, drawing, compositing and encoding without leaking Skia types into Core or Application.
6. Preserve streaming, cancellation, memory bounds, Native AOT compatibility and current file/database behavior.

## Current structure

The solution already has the right four-project starting point:

- **Core** — domain models and ports.
- **Application** — use cases and orchestration.
- **Infrastructure** — SQLite, HTTP/provider adapters, file operations and image processing.
- **App** — Avalonia views, feature presenters and composition.

Do not add more projects just to create layers. Keep the four existing projects until a real deployment or dependency boundary requires another host.

## Findings from the main baseline

### 1. Presentation owns too much workflow logic

The most obvious hotspots are:

- `Features/LocalLibrary/LocalLibraryController.cs` — about 63 KB; combines scanning, filtering, preview navigation, sorting/undo, duplicate workflows and tag editing.
- `Features/Gallery/GalleryController.*.cs` — partial files total well over 200 KB. Splitting one class into partial files improves navigation, but does not separate responsibilities: all parts still share one large mutable state and lifecycle.
- `GalleryImageViewerWindow.cs` — about 48 KB; viewer UI and workflow state need a gradual separation.
- `Features/Compression/Views/CompressorView.axaml.cs` — UI and compression orchestration should be checked for leakage into the view.

**Direction:** extract one cohesive use case at a time into Application. Keep Avalonia controls, dispatcher calls, dialogs and view rendering in App. Do not replace the controllers with a framework-heavy MVVM layer or introduce a mediator/DI framework solely for this cleanup.

### 2. Composition root is not yet a clean boundary

`DesktopComposition` is a useful start, but feature controllers still receive or reach into concrete infrastructure and UI-specific stores. For example, the gallery controller takes the whole composition object and directly references concrete queue, provider and settings implementations.

**Direction:** register concrete adapters in `DesktopComposition`, expose only the narrow application services required by a feature, and avoid passing the entire composition container into controllers. A feature should not resolve unrelated services.

### 3. Similar concepts have accumulated parallel contracts

The tree contains both `GallerySourceProviderRegistry` and `ImageSourceProviderRegistry`, multiple result wrappers, and several stream-owning response wrappers. Some are legitimate because gallery search, image sources and HTTP response lifetimes are different concepts; do not merge them by name alone.

**Direction:** before consolidating any pair, document the distinct responsibility and compare call sites. Remove only demonstrably duplicate behavior. Prefer one clear policy implementation over generic helper frameworks.

### 4. Core boundary needs to stay strict

Core should remain free of Avalonia, SkiaSharp, SQLite, HttpClient and platform-specific types. Application should depend on Core contracts only. Infrastructure implements those contracts. App is the composition root and presentation host.

Skia-specific types should remain in Infrastructure (or App only for the final Avalonia bitmap handoff). Core contracts should expose provider-neutral pixel buffers/metadata or operation results, not `SKBitmap`, `SKImage`, `SKCodec` or `SKCanvas`.

### 5. SkiaSharp is present but image pipelines are not yet unified

Current implementations include:

- `Imaging/SkiaImagePreviewProvider.cs` — bounded decode, canonical BGRA premultiplied output, decode concurrency and a fallback decode path.
- `Imaging/SkiaGalleryThumbnailRenderer.cs` — a separate bounded decoder and a Skia composition pipeline (blurred cover, transparency grid, contained image and border).
- `Compression/SkiaImageCompressor.cs` — still-image decode, orientation handling, encoding and temporary-file finalization.
- `App/SkiaPreviewBitmapFactory.cs` — copies the provider-neutral preview buffer or an SKBitmap into an Avalonia WriteableBitmap.

There is overlapping decode/target-size/pixel-normalization code. The gallery renderer also has both SKBitmap and ImagePreview entry points.

**Direction:** introduce a small Infrastructure-level image pipeline only where it removes real duplication:
- one bounded decode policy (dimensions, pixel format, alpha format, frame policy and decode limits);
- explicit operations for preview decode, thumbnail composition and compression;
- one well-defined ownership rule: returned SKBitmap/SKImage objects are caller-owned and disposable; provider-neutral ImagePreview owns its byte array;
- keep UI bitmap conversion at the App boundary.

Do not make a universal image-processing abstraction with dozens of options. Prefer small concrete services and focused options records.

## Progress log

### Completed on the working branch

- Added `LocalLibrarySearch` as a focused, UI-independent parser/matcher for the Local Library query syntax. The controller now delegates matching and tag-metadata demand detection to it.
- Added focused tests for name/extension/regex/tag prefixes, local/source tag separation, quoted phrases, negation, invalid regex handling and explicit include/exclude filters.
- Extracted duplicate scan result-to-label projection into `DuplicateHighlightBuilder`. The controller now only applies the resulting labels to the observable collections and updates status text.
- Added tests for empty scan results, unique labels, exact-vs-visual precedence, recoverable-byte formatting and case-insensitive normalized paths.
- Extracted the Local Library duplicate-finder/review workflow into `LocalLibraryDuplicateController`. The main presenter now forwards the XAML review event and delegates refresh/open operations; duplicate repository/scanner dependencies are no longer stored by the main presenter.
- Kept both extracted classes internal; no new public extension point was introduced.
- Extracted Local Library tag editing into `LocalLibraryTagEditorController` and include/exclude filtering into `LocalLibraryTagFilterController`; `LocalLibraryTagController` is now a small coordinator. The main controller supplies existing collections and callbacks; SQLite repositories and the local/provider origin split remain unchanged.
- Extracted tag text normalization into `LocalLibraryTagName` and added focused normalization tests.
- Added the Core `IMediaAssetRegistrar` port; Infrastructure's `MediaAssetRegistrar` implements it, and `DesktopComposition` exposes the port rather than the concrete adapter.
- Wired the existing Application `AssignTagsUseCase`, `RemoveTagsUseCase` and `SearchTagsUseCase` into the Local Library tag presenter, and added the matching `GetOrCreateTagUseCase` for filter chips. The existing `ITagRepository` remains the read/query port for asset-tag hydration and display.
- Kept asset identity freshness checks and UI projection in App. Do not create a second tag workflow; any further Application extraction should reuse these use cases and add only a cohesive query/use case that has a real consumer.
- Started the Skia phase by adding `SkiaBitmapDecoder` in Infrastructure. Preview and gallery-thumbnail decoding now share target-size calculation, BGRA8888/premultiplied allocation, decode-result handling and `ImagePreview` buffer conversion. The preview provider retains its source-reopen fallback; the thumbnail renderer retains strict decode behavior.
- Added a shared `SkiaImageOrientation` implementation in Infrastructure.Imaging and routed duplicate hashing and compression through it, removing the compressor's dependency on the Duplicates namespace.
- Applied the codec's EXIF origin during bounded preview/gallery decoding, so preview and thumbnail dimensions and pixels now follow the same orientation policy as perceptual hashing and compressed output.
- Adjusted bounded decode sizing for 90°/270° EXIF rotations so the final oriented preview still fits the caller's width and height limits. The rare fallback path reuses the origin discovered during the first decode attempt and does not open an extra metadata stream.
- Expanded orientation coverage to verify the complete pixel mapping for all eight EXIF values and added a rotated-JPEG preview dimension test. These tests are authored but have not been run.
- Build, unit tests and CI have intentionally not been run, per the requested workflow. Source-level checks only were performed; the next validation run is deferred until explicitly requested.

These are App-level presentation policies, not yet Application use cases. Keep them there until a second consumer justifies moving them inward.


### Gallery thumbnail pipeline audit

- The decoded Avalonia bitmap cache is independently byte-bounded at 128 MiB. Its LRU eviction calls `GalleryPostPreview.ReleaseThumbnail()`, so an evicted item no longer retains its decoded pixels; the post and its successful-load state remain available for viewport rehydration.
- The compressed thumbnail cache is independently byte-bounded at 64 MiB. Only responses up to 512 KiB are retained; a larger response is decoded and then discarded, so revisiting that item can require another provider request. This is a deliberate memory-versus-network trade-off, not a second decoded-image cache.
- Gallery background batches and visible-window restoration share one gallery cancellation token and are guarded by mutually exclusive loading flags. The bounded channel has at most twice the configured worker count queued, and the worker count is clamped to 1–8. Scrolling requests restoration; it does not create a second background producer.
- Bitmap ownership is explicit: the Skia tile is disposed after its pixels are copied into an Avalonia `WriteableBitmap`; the LRU owns the item's residency policy; `GalleryPostPreview` disposes replaced/released bitmaps; controller reset and disposal clear the LRU and dispose remaining previews.
- The controller now detaches `OnGalleryResultsScrollChanged` from the discovered `ScrollViewer` during disposal, avoiding a stale event subscription while the view is being torn down.
- No duplicate in-flight request for the same post is expected from viewport restoration because restore and background loading are mutually guarded. There is no URL-level in-flight deduplication across *different* posts that happen to share one preview URL; do not add that complexity unless duplicate URLs are observed in provider data.
- The two cache budgets are separate, not one global process-memory ceiling. During network reads, each worker can temporarily hold a MemoryStream buffer and the resulting byte array (up to the 4 MiB response limit); with eight workers this can add transient memory beyond the 64 MiB compressed cache and 128 MiB bitmap cache. Keep this distinction visible in future memory tuning rather than describing the current limits as a 192 MiB hard total.
- The current tile renderer decodes source pixels to a bounded 420×420 intermediate and composes a 256×256 tile for gallery cards. The shared decoder's global 4,194,304-pixel cap is therefore a safety ceiling, not the normal gallery tile allocation.
- No cache-size or concurrency defaults were changed in this audit: there is not yet profiling evidence that justifies changing user-visible throughput or cache behavior. Tests/build/CI remain deferred until explicitly requested.


### Gallery image viewer audit

- The viewer now uses an App-layer `GalleryViewerController` and presentation-only `GalleryViewerState`. Navigation policy remains in the pure Application `GalleryViewerNavigator`; do not reintroduce ViewModel commands.
- `GalleryImageViewerWindow` now retains Avalonia presentation, bitmap decoding/ownership, animation, zoom, save/convert and sequential UI integration. Original acquisition, provider count lookup, local/provider selection, retry/fallback, disk-cache coordination and prefetch lifecycle are delegated to `GalleryViewerMediaSession` and `GalleryViewerMediaAcquisitionService`.
- Found and fixed an ownership bug in the viewer-scoped disk LRU: prefetching the next original could evict the currently displayed original when their combined size exceeded the 768 MiB cache budget. The active cache key is now pinned; trimming evicts the oldest non-active entry first. If the active original alone exceeds the budget, it remains available until it is no longer active.
- `GalleryViewerMediaSession` cancels and awaits its previous prefetch before changing the active cache key, pins the newly loaded cache entry, and owns the next prefetch task. Sequential mode continues to own its staged file directly and bypasses the disk cache.
- Window shutdown cancels and awaits the active media load; disposing `GalleryViewerMediaSession` cancels and awaits its prefetch before disposing the viewer cache. This prevents in-flight staging/cache operations from racing cache disposal and staged-file cleanup.
- Save operations now hold navigation stable: previous/next buttons and keyboard navigation are disabled while saving, save buttons are disabled to prevent overlapping writes, and window shutdown awaits the active save before staged-file/cache cleanup. This closes the race where navigation could unpin and evict the original while save/conversion still reads its staged path. Save-task tracking is UI-owned for now and should move with the future media-session extraction only if that session becomes the owner of save-file lifetime.
- Added a focused disk-cache test proving that a prefetched item is evicted rather than the active original when the cache budget is exceeded. The test is authored but has not been run.
- Memory note: still images are staged to disk; animated GIF/WebP additionally retain the complete encoded file in a managed byte array while playing. The decoder caps each animation frame at 256 MiB decoded, but the encoded animation buffer can still be as large as the viewer's 512 MiB staged-file limit. Keep this as a separate future memory-policy decision; do not silently lower accepted file sizes without a product decision.
- [x] Media staging/retry/cache/prefetch coordination now lives behind the App-level `GalleryViewerMediaSession`; the window no longer owns provider count lookup, original-source selection, acquisition retries, cache pinning or prefetch cancellation/task state. Skia native objects remain outside Application/Core.

### Gallery viewer media session — step 1

- Added the App-level `GalleryViewerMediaSession` and moved on-demand original acquisition into it: local indexed-file staging, provider stream opening, the 512 MiB transfer limit, retry delays and alternate-URL fallback.
- The session returns a small result containing the verified staged file and its local/sample origin flags. The follow-up also moved provider media-count lookup (preserving unknown counts) and acquisition error classification into this session. It does not expose Avalonia or Skia types.
- At this first slice the window still owned cache lookup/storage and prefetch; those responsibilities were moved in the follow-up step below. Preview decoding, animation and save operations remain presentation concerns.
- Sequential downloads use the same staging path as interactive viewing, preserving the existing original bytes and SHA-256 result.
- The follow-up slice moved cache coordination and prefetch into the same session. The window retains ownership of the currently presented staged-file reference because save/convert reads it; cache-owned files are released by cache disposal.
- No build, test or CI run was performed.
- Build, tests and CI remain deferred until explicitly requested.

### Gallery viewer animation player — step 1

- Added `GalleryViewerAnimationPlayer` to own animated GIF/WebP metadata, encoded-byte retention, frame durations, repeat counters, playback timer, pause/replay and frame decoding.
- The player uses `GalleryViewerImagePresenter` to create Avalonia bitmaps and emits completed frames to the window. The window remains the owner of the displayed bitmap and handles image assignment, zoom and disposal of replaced frames.
- Moved animated-file metadata probing and encoded-byte loading into the player. Unsupported or non-animated variants continue through the regular file-backed image presenter path; the existing original-only save policy for GIF and supported animations is preserved.
- Playback cancellation is scoped to the loaded animation. Stopping/replacing an animation cancels frame work; decoded frames that lose the race with cancellation are disposed rather than published.
- The window no longer owns frame counters, encoded animation buffers, playback timer or frame-advance logic. It only wires player events to the UI and forwards the play/pause command.
- No build, tests or CI were run. Validation remains deferred until explicitly requested.

### Gallery viewer image presenter — step 1

- Added an App-level `GalleryViewerImagePresenter` for decoding staged still-image files and PNG animation frames into Avalonia `Bitmap` instances.
- Moved the 4096-pixel preview-width policy and decode work off the window into the presenter. File streams and frame-memory streams are created and disposed on the decode worker.
- The presenter checks cancellation after native bitmap creation and disposes a just-created bitmap if the request was cancelled before ownership could be returned.
- The window still owns the displayed bitmap, assigns it to the Avalonia `Image`, applies fit/zoom, and disposes replaced/current bitmaps. Animation timing, frame selection, encoded-byte retention and playback controls remain window responsibilities.
- No Core/Application contracts, Skia ownership, original staging, disk-cache policy, save behavior or sequential workflow were changed.
- No build, tests or CI were run. Validation remains deferred until explicitly requested.

### Gallery viewer media session — step 2

- Moved viewer disk-cache ownership into `GalleryViewerMediaSession`: cache lookup, storage, active-key pinning, cache-hit reporting and async disposal now go through the session.
- Moved next-item prefetch into the session as well. It checks the provider's known media count, reuses an existing cache entry, stages through the same local/provider acquisition path, and stores the verified original in the disk LRU.
- Prefetch now shares retry and alternate-original URL handling with on-demand loading rather than maintaining a second, simpler network acquisition path.
- The session now owns the prefetch cancellation source/task and cancels/awaits it before on-demand acquisition or disposal. `GalleryViewerController` selects the next navigator position after a successful load; the window's small adapter passes that position and the local-file index to the session.
- The session ignores new prefetch requests after disposal begins. Shutdown awaits the active load and save in the window, then session disposal awaits the final prefetch before disposing the cache.
- The active cache key remains pinned after a cache hit or newly staged load. On-demand acquisition first cancels and awaits prefetch, then clears the active key; the next load pins its own key before another prefetch starts. The existing LRU policy still evicts non-active entries first.
- Save/navigation lifetime remains guarded in the window: navigation buttons and keyboard navigation are disabled during save, and shutdown awaits the active save before disposing the session/cache. Sequential mode continues to own its staged file directly and bypasses the cache.
- Added an App test covering prefetch-to-load cache reuse, ensuring the provider is called once and the cached staged file is removed when the session is disposed. Existing Infrastructure coverage continues to verify active-entry protection when the disk budget is exceeded. Tests are authored but not run.
- No build, tests or CI were run, as requested.

## Target dependency flow

```
Avalonia Views / Feature Presenters
              |
              v
       Application use cases
              |
              v
       Core models + ports
              ^
              |
 Infrastructure adapters
 (SQLite, filesystem, HTTP, Skia)
```

The composition root in App wires the concrete implementations. Dependencies must not point from Core/Application back to App or Infrastructure.

## Refactoring sequence

### Phase 0 — protect the baseline

- Keep all work on this branch, created directly from `main`.
- Run restore, Release build, all tests and Native AOT publish before/after risky slices.
- Keep automatic CI on `main`; do not trigger CI for the refactoring branch until the user requests a validation run.
- Record behavior-sensitive areas: SQLite schema and migrations, tag identity, local/source tag separation, queue recovery, file atomicity, provider pagination, cancellation and preview cache limits.

### Phase 1 — make the code navigable

- Keep one top-level type per file.
- Rename partial controller files only when their responsibility is accurate; do not treat file splitting as architectural separation.
- Extract repeated event wiring and view construction only when the resulting helper has one clear owner.
- Replace magic numbers with named options/constants at the boundary where the policy is configured.
- Remove unused fields/usings and stale compatibility wrappers after call-site and test verification.
- Keep public APIs small; prefer internal implementation types where possible.

### Phase 2 — move feature workflows out of presentation

Suggested order:

1. **Local library search/filter** — move tag/query matching and result projection into Application; App retains collection updates and selection rendering.
2. **Local library tagging** — keep tag persistence behind Core ports; extract assign/search/remove orchestration; preserve existing SHA-256 asset identity and existing files' tag registration behavior.
3. **Local scan and preview** — use a streaming catalog use case and a preview request coordinator with cancellation; UI should not own file enumeration or decode policy.
4. **Gallery search/session** — keep provider pagination and aggregation in Application; move session state mapping out of the large controller.
5. **Gallery thumbnail/preview loading** — use a single bounded request pipeline with generation-based stale-result rejection and explicit cache ownership.
6. **Queue and download workflows** — one application-level workflow for queue, sequential and bulk downloads; preserve SQLite durability and current recovery semantics.
7. **Duplicate review and compression** — move orchestration into Application; keep Skia/OpenCV implementations in Infrastructure.

Each slice should be independently buildable and testable. Avoid a single large rewrite.

### Phase 3 — focused Skia improvements

1. **One decode policy:** centralize safe bounds, pixel format, alpha normalization, decode-result handling and frame selection.
2. **Correct orientation:** ensure EXIF orientation is applied consistently to previews, gallery thumbnails and compressed outputs. Add fixtures for all supported orientations.
3. **Animation policy:** keep still preview and animated frame extraction explicit. Do not accidentally decode all frames for a thumbnail.
4. **Resize quality:** use Skia's sampling options appropriate to downscaling; compare visual quality and decode cost on representative large images.
5. **Thumbnail composition:** keep cover/contain/checkerboard/blur as a pure Skia drawing operation, configurable only for actual UI variants.
6. **Memory limits:** validate dimensions before allocation, bound decode concurrency, avoid duplicate full-size buffers, and dispose every native Skia object deterministically.
7. **Encoding:** preserve source files, metadata/orientation expectations and atomic output behavior; verify output format/quality and no-savings behavior.
8. **Diagnostics:** measure decode time, encoded dimensions, bytes allocated and cache hits without logging private file contents.

SkiaSharp remains an Infrastructure implementation detail. Never expose native Skia objects through Core or Application.

### Phase 4 — simplify extension points

- A new gallery provider should require one Infrastructure adapter plus registration, not edits to UI conditionals.
- A new image operation should be one Application use case plus one Infrastructure implementation and a thin App entry point.
- A new local-library filter should extend a query model and its tests, not add another parallel list of controller fields.
- Capabilities should be explicit in provider contracts; avoid provider-name checks in presentation code.

## Working rules

- Prefer straightforward code over speculative abstractions.
- No service locator and no passing the whole composition root into feature controllers.
- No generic repository/unit-of-work layer over SQLite without a concrete need.
- No duplicate models that only rename the same data.
- No Skia/Avalonia types in Core or Application.
- No sync-over-async, unbounded task fan-out, unbounded image caches or unbounded image allocations.
- Every asynchronous operation accepts and propagates a CancellationToken where cancellation is meaningful.
- Every extracted policy has focused tests; tests should assert behavior, not private implementation details.
- Preserve database compatibility and existing user data. Schema changes require explicit migrations and migration tests.

## Definition of done for each slice

- Release build succeeds.
- Relevant unit/integration tests pass.
- Native AOT publish succeeds.
- No dependency-direction violation is introduced.
- No user-visible behavior regression in local browsing, tagging, gallery search, downloads or image output.
- The change reduces responsibility or duplication in a measurable way and does not add abstraction without a consumer.

- Added rotated-JPEG preview and compression-output tests, including a non-square preview-bound case. These tests are authored but have not been run.

- Made Skia resampling explicit for preview normalization and gallery cover/contain rendering. These presentation paths use linear sampling rather than relying on the default nearest-neighbour mode. Perceptual-hash normalization deliberately retains Skia's previous default sampling to avoid silently changing persisted pHash semantics; any future hash-algorithm change must include a version/migration strategy.

- Tightened native-buffer ownership in the shared decoder: cache and validate the native pixel pointer before copying, and dispose the destination bitmap if preview-buffer conversion fails. Added exception-safe disposal to perceptual-hash normalization as well.

- Removed the preview provider's unbounded `SKBitmap.Decode(stream)` fallback. If BGRA scaled decode is rejected, the provider retries through `SKCodec.GetPixels` using RGBA output at the same bounded dimensions; the result is then normalized back to canonical BGRA premultiplied pixels.
- Added a shared decode-output ceiling of 4096 pixels per dimension and 4,194,304 pixels total. This also protects callers that accidentally request very large preview bounds; no source image is upscaled.
- Capped each preview provider's concurrent decode slots at four (default remains two), even if a caller supplies a larger value.
- Added tests for the global pixel budget and bounded RGBA fallback normalization. They are authored but not executed.

### Gallery viewer save and conversion audit — analysis only

- `SaveCurrentCoreAsync` currently owns four concerns: choosing the output format, showing the Avalonia save picker, converting image pixels with Skia, and writing the resulting bytes. The picker/status/selected destination belong to the window; pixel conversion does not.
- There is no existing general-purpose viewer converter to reuse. `Infrastructure/Compression/SkiaImageCompressor` is related but has different semantics: it writes a compressed sibling file, applies an explicit 128 MiB decoded-image budget and EXIF orientation, handles animated inputs as skipped, and uses temporary-file finalization. Reusing it directly for Save As would change behavior. Reuse its proven decode/orientation safeguards when designing a narrow conversion path, not its whole compression workflow.
- The viewer currently calls `SKBitmap.Decode` and `SKImage.Encode` directly from App. This bypasses the Infrastructure decode/orientation policy and makes App own a Skia implementation detail. The conversion path does not explicitly apply `SkiaImageOrientation`; verify EXIF-rotated JPEG output before changing it.
- Conversion currently materializes a full decoded `SKBitmap`, an encoded `SKData`, and a managed `byte[]` copy. The staged source can be up to 512 MiB; there is no viewer-conversion decoded-pixel budget. Do not silently apply the preview's 4,194,304-pixel cap to full-resolution exports: choose an export-specific safety policy that preserves expected output dimensions.
- The conversion runs on `Task.Run`, so it does not block the UI thread, but it has no cancellation token. Window shutdown waits for the active save before releasing the staged original; retain that lifetime guarantee if conversion is moved.
- The two output paths intentionally differ today: Save to configured folder uses `IMediaFileStore.SaveAtomicallyAsync` with output length and SHA-256; Save As writes directly to the `IStorageFile` returned by Avalonia's picker. Preserve this distinction unless atomic replacement semantics for picker-backed storage are explicitly designed.
- The picker call is outside the save method's `try` block. A picker exception can escape the save workflow instead of being translated into the existing status message. This is a focused error-handling issue, not a reason to move dialogs into an exporter.
- `SaveCurrentAsync` re-enables both save buttons in `finally` whenever `_loadedMedia` is non-null, without checking `_sequentialMode`. Since sequential processing calls this same method, the buttons can become enabled during sequential operation even though `LoadCurrentAsync` initially disables them. Preserve sequential mode's disabled-control policy when correcting this.
- The original-only format guard compares `extension` with `gif` although `GetImageExtensionAsync` returns dotted extensions such as `.gif`. Supported GIF animation is protected by `isSupportedAnimation`; a GIF that falls back from animation decoding may therefore expose conversion options unexpectedly. Verify and cover this fallback case.
- The selected format controls the encoded bytes, while the Save As picker allows all image extensions. If a user manually changes the suggested extension, the filename can disagree with the actual encoded format. Decide whether to constrain the picker or normalize the extension as part of a behavior-focused follow-up.
- No code or behavior was changed during this audit. Recommended extraction boundary: keep save dialogs, destination selection, status and sequential outcome accounting in `GalleryImageViewerWindow`; move only still-image decode/orientation/encode into a narrow Infrastructure conversion operation. Keep output stream/file finalization at the caller initially, so the existing atomic-folder-save and picker-save contracts remain unchanged. Introduce a Core port only if the composition boundary needs it; do not create a generic export framework.
- Before extraction, add focused tests/fixtures for PNG/JPEG/WebP output, EXIF-rotated JPEG, alpha-to-JPEG behavior, unsupported/animated GIF fallback, dimensions above the export safety threshold, and output hash/length. Author tests but do not run them until explicitly requested. Build, tests and CI remain deferred.

### Gallery viewer Skia conversion extraction — step 1

- Added `Infrastructure/Imaging/SkiaImageConverter` and moved still-image decoding, EXIF orientation, PNG/JPEG/WebP encoding and SHA-256 calculation out of `GalleryImageViewerWindow`.
- The export policy is independent of preview decoding: maximum dimension 32,768 px and maximum decoded working bitmap set 128 MiB. For EXIF orientations that require a second bitmap, both source and oriented buffers count toward that 128 MiB peak. This permits full-resolution exports well above the 4,194,304-pixel preview cap while bounding native bitmap memory.
- The converter runs on a worker task, checks cancellation between native processing stages, rejects multi-frame inputs in the still-image path, and disposes codec/bitmap/image/encoded Skia objects deterministically. The source file is opened read-only and never modified.
- JPEG quality remains 95; PNG and WebP quality remain 100. The returned byte array and SHA-256 are passed to the existing save flow.
- `DesktopComposition` owns the converter instance and passes it to both regular and sequential viewer construction paths.
- Save dialogs, format selection, suggested filenames, direct `IStorageFile` writing, atomic folder writing, output-length/hash handoff and sequential outcome accounting remain in `GalleryImageViewerWindow` unchanged.
- Added Infrastructure tests for all three output formats, SHA-256 consistency, EXIF rotation and rejection above the export working-set budget. Tests are authored but not run.
- No build, tests or CI were run. The current limit bounds decoded native bitmap working memory; encoded `SKData` plus the returned managed byte array still add output-size-dependent memory. A future streaming encoder would be a separate change and is not part of this extraction.

### Gallery viewer sequential workflow — audit and extraction, step 1

- Audited the sequential workflow before extracting it. The old window loop owned post/media traversal, cursor progression, pause/stop flags, saved/failed counters, outcome-journal writes and the calls into loading/saving.
- Lifecycle findings:
  - The sequential loop task was not retained by the window. Shutdown awaited the active media load and save, but could finish while the outer traversal or an outcome-journal write was still running.
  - The first provider media-count request could start before `_loadCancellation` existed, so Stop could not cancel that initial enumeration.
  - Pause was boundary-based: a media item already being loaded/saved completed, then the cursor remained on the next item for Resume. This behavior is preserved.
  - `SaveCurrentAsync` re-enabled the Save buttons in its `finally` block without checking sequential mode. The buttons now remain disabled until sequential processing ends or is stopped.
- Added `GalleryViewerSequentialSession` to own traversal, current post/media cursor, pause/resume gate, stop cancellation, completion state, saved/failed counters and outcome-journal persistence. The session uses the existing provider registry and journal; no new persistence model or schema was introduced.
- Kept Avalonia-specific work in `GalleryImageViewerWindow`. The window supplies a callback that loads and saves one media item, plus a small position callback to update the existing ViewModel and UI. The per-item result is a separate small type.
- Stop now cancels the session token. That token is linked into the current viewer load and propagated through conversion, output stream copying/flushing and atomic folder save. A completed item's journal record is still written even if Stop is requested immediately after that item.
- Window shutdown now stops and awaits the entire sequential session before releasing the active staged file, image resources and media cache. The session's cancellation source is disposed as part of that shutdown.
- Tracked whether the currently displayed staged original is owned by the disk cache. This ensures a sequentially staged file is deleted on navigation or window close even after the session has naturally completed or was stopped from the main panel; cache-owned files remain untouched.
- The main-panel Stop action now awaits the session before re-enabling viewer navigation and save controls, preventing a newly started manual navigation from overlapping the final cancellation/cleanup of the sequential item.
- Added App tests for pausing between media items, resuming from the next item, and cancelling/awaiting a blocked initial media-count request. Tests are authored but not run.
- No build, tests or CI were run. Existing sequential output naming, original/converted format selection, SHA-256 verification, reduced/sample status and journal schema remain unchanged.

### Gallery viewer UI coordination audit — analysis only

No code was changed during this audit. The current responsibility split is:

- `GalleryViewerController` owns UI interaction sequencing; `GalleryViewerState` owns only the visible projection; `GalleryViewerNavigator` owns pure post/media navigation rules in Application.
- `GalleryViewerMediaSession` owns original acquisition, local/provider fallback, retry, disk-cache residency and prefetch. This boundary is already appropriate.
- `GalleryViewerImagePresenter` owns conversion of staged files / animation PNG frames into Avalonia `Bitmap` instances. The window remains the bitmap owner and disposes replaced/current images.
- `GalleryViewerAnimationPlayer` owns GIF/WebP frame decoding and playback state.
- `GalleryImageViewerWindow` should remain the Avalonia composition/presentation coordinator: image source, zoom, title/status display, button state, picker dialogs, output destination and the wiring between the ViewModel and media/animation components. It should not become another workflow/service layer.

#### Findings

1. **Navigation cancellation is not propagated.** `LoadMediaForViewModelAsync` accepts the ViewModel's `CancellationToken` but calls `LoadCurrentAsync()` without passing it. The linked token source in the window therefore does not observe cancellation requested by the navigation command. Pass the token through; keep the existing external-token-to-load-CTS linking.
2. **Loading and navigation currently communicate through mutable side channels.** The callback checks `CurrentPost` / `MediaIndex`, then the window reads and writes the ViewModel cursor through `_index`, `_currentMediaIndex` and `_currentMediaCount`. `_lastLoadOutOfRange` is another mutable side channel used to reconstruct `GalleryViewerLoadResult`. Prefer a direct load result from the window's load operation, rather than a shared boolean flag.
3. **Error handling is split across two owners.** The window classifies provider/media errors, recognizes out-of-range errors, decides whether a verified original is still saveable when preview decoding fails, and writes detailed UI status. The ViewModel separately catches exceptions and maps results to generic status strings. The window should own media-specific recovery decisions; the ViewModel should own navigation outcomes and generic navigation state. Avoid translating the same exception/status twice.
4. **Status has two writers.** `SetStatus` writes both the Avalonia `TextBlock` and `GalleryViewerViewModel.Status`, while the ViewModel also writes its own status during navigation. Make the ViewModel status the single observable value and let the window's property-change handler render it; keep media-specific messages authored by the window through the ViewModel's status setter.
5. **Sequential cursor is mirrored into the ViewModel.** `GalleryViewerSequentialSession` is the authoritative traversal cursor, but its callback writes that position into the ViewModel, and the window's load path then reads the mirrored values. Treat the session as the source of truth during sequential operation and the ViewModel cursor as presentation/navigation state. Do not introduce a second navigation abstraction to solve this.
6. **LoadCurrentCoreAsync mixes coordination and presentation.** It cancels/awaits prefetch, clears the active cache pin, replaces the load CTS, releases the previous staged file, acquires the next original, probes animation, decodes the preview, updates controls/title/status, and starts prefetch. The UI updates belong in the window; cancellation, staged-file ownership and acquisition are already partly delegated to the media session. A future cleanup should make the phases and cleanup ownership explicit without moving Avalonia objects into Application.
7. **The active-load task is only a shutdown handle.** `_activeLoadTask` is awaited on close, but it is not a request identity/generation guard. If load entry points become concurrent, an older completion could still update the UI after a newer request. Do not add a generation mechanism speculatively; first make cancellation propagation correct and confirm whether overlapping requests remain possible.
8. **The ViewModel's responsibilities are otherwise coherent.** It owns navigation planning, command enablement, and the mapping of `Loaded / OutOfRange / Failed` into navigation behavior. It should not gain Avalonia `Bitmap`, file picker, cache, provider or logger dependencies.

#### Recommended next implementation slice

- First fix cancellation propagation from `LoadMediaForViewModelAsync` into `LoadCurrentAsync`.
- Replace `_lastLoadOutOfRange` with a direct `GalleryViewerLoadResult` return from the load boundary, preserving the existing `Loaded / OutOfRange / Failed` behavior.
- Make ViewModel status the sole status state and have the window render it.
- Clarify sequential cursor mirroring and load-phase ownership only after the above changes are independently reviewed.
- Do not extract another class yet. The current window is still the correct Avalonia coordinator; the immediate debt is duplicated state and split result/status handling, not a missing generic service.

No build, tests or CI were run, as requested.

## Transparency preview presentation

- Added `TransparencyCheckerboard` in the App UI layer. It paints a neutral dark checkerboard behind the source image; decoded pixel data and alpha values are not modified.
- Local Browser's main preview, Gallery Browser's selected-image preview, and Gallery Browser result thumbnails now use the checkerboard as a presentation background.
- The checkerboard is rendered independently beneath each Avalonia `Image`, so fully transparent pixels reveal the pattern and semi-transparent edges blend with it naturally.
- The supplied sample is an 886×2048 RGBA WebP, not a PNG: 928,864 fully transparent pixels, 282,202 partially transparent pixels, and 603,462 opaque pixels. It is therefore a useful regression sample for both transparency and semi-transparency.
- The preview surface remains clipped to its rounded container. The image retains `Stretch=Uniform` in the Local Browser and selected-image preview; thumbnails retain `UniformToFill`.
- No decoder, color conversion, alpha premultiplication, or cache policy was changed.
- Build, tests and CI were not run.

## Local Browser alpha-transfer diagnostics

- Added `Trace.WriteLine` diagnostics around `LocalLibraryController.CreateBitmap`.
- On each selected preview, the output records source filename, dimensions, canonical BGRA8888/Premul source contract, source stride and buffer length.
- The Skia-side byte array is scanned for fully transparent, partially transparent and opaque pixels, alpha range, and pixels violating the premultiplied-alpha invariant (a color component greater than alpha).
- After copying into Avalonia `WriteableBitmap`, the target stride, pixel format and alpha format are logged, and alpha-category counts are measured again from the locked target memory.
- Preview exceptions are logged with the full exception and source path.
- Logging uses `System.Diagnostics.Trace`; the app already configures Avalonia `.LogToTrace()`, so inspect the Visual Studio Output window (Debug) or the process trace output.
- This is diagnostic instrumentation only. No pixel format, alpha format, decoder, or rendering behavior was intentionally changed.
- Build and tests were not run.

## Bounded preview fallback for codecs without arbitrary scaling

- The Local Browser diagnostic exposed `SKCodecResult.InvalidScale` for the supplied `.png` file. This occurs before Avalonia bitmap creation: the codec rejected the arbitrary output dimensions requested by `SKCodec.GetPixels`.
- Updated `SkiaBitmapDecoder.TryDecodeBounded`: when scaled decode returns `InvalidScale`, it retries native-size decode only if source dimensions fit within the existing global 4,194,304-pixel budget.
- The native bitmap is then orientation-corrected and resized in memory to the same requested/global preview bounds. The output remains canonical in the requested color/alpha format.
- Sources larger than the global pixel budget are not decoded at native size as a fallback; the decoder returns the failure rather than allocating an unbounded full-resolution bitmap.
- Added a regression test for an 886×2048 PNG requested at 2560×1600, covering a codec that rejects arbitrary scaling.
- Build and tests were not run.

## Gallery Viewer decode performance follow-up

- Reduced the still-image and first-animation-frame decode width from 4096 to 3072 pixels.
- Changed Avalonia decode interpolation from HighQuality (the default) to MediumQuality to reduce resampling CPU cost while retaining smoother output than LowQuality.
- Added a process-wide single decode slot. Avalonia's synchronous native decode cannot be interrupted once started; rapid navigation previously allowed cancelled decode work to continue while a newer decode began. New requests now wait cancellably, preventing multiple native decoders and their temporary buffers from accumulating.
- Added `[GalleryViewer.Decode]` trace output with elapsed decode time, resulting dimensions and estimated BGRA bitmap memory.
- Cancellation is still checked after native decode; a bitmap produced for a stale request is disposed before it can be published.
- This is a conservative first optimization, not a replacement of Avalonia's decoder with Skia. It preserves Avalonia's format support and avoids introducing a second pixel-buffer conversion path.
- Build and tests were not run.

## EXIF orientation transform optimization

- Replaced the per-pixel `SKBitmap.GetPixel` / `SetPixel` loop in `SkiaImageOrientation.Apply` with one affine `SKMatrix` and one `SKCanvas.DrawBitmap` call.
- The old implementation created an `SKCanvas` indirectly through every `SetPixel` call. The new implementation creates one canvas per oriented image and performs a single draw.
- Explicit transforms cover all eight EXIF orientation values, including dimension swaps for orientations 5–8.
- The destination remains BGRA8888 with premultiplied alpha. The source bitmap is not modified, and the returned bitmap remains caller-owned.
- Added pixel-coordinate regression tests for all eight orientations and a semi-transparent pixel preservation test.
- This is a CPU-side Skia raster operation; it does not introduce a GPU context or change image decoding.
- Build and tests were not run.

## Gallery Viewer load coordination follow-up

- Propagated the `CancellationToken` supplied by `GalleryViewerViewModel` through `LoadMediaForViewModelAsync` into the window's load operation and its linked load token. Previously the callback discarded that token and called `LoadCurrentAsync()` without it.
- Replaced the mutable `_lastLoadOutOfRange` side channel with an explicit `GalleryViewerLoadResult` return from the window load boundary. Provider out-of-range errors now return `OutOfRange`; successful loads and ordinary failures return their corresponding enum values.
- The active-load shutdown handle now tracks `Task<GalleryViewerLoadResult>`.
- External cancellation is rethrown to the ViewModel, which already owns the cancelled status transition. Cancellation caused by superseding an internal load returns `Failed` without being misreported as an external cancellation.
- Made `GalleryViewerViewModel.Status` the sole status state. The window's existing `PropertyChanged` handler renders it, and the window's `SetStatus` no longer writes the TextBlock directly.
- Kept sequential loading behavior: it still awaits the same window load boundary and validates the resulting staged media before saving.
- No new class or navigation abstraction was introduced.
- Build, tests and CI were not run.


### Gallery Viewer sequential cursor and load phases — step 2

- Removed the position-change callback from `GalleryViewerSequentialSession`. The session retains the authoritative traversal cursor internally and passes the exact post/media indices to the per-item processing callback; it no longer pushes a mirrored cursor into the ViewModel.
- The window no longer exposes cursor aliases backed by the ViewModel. Manual navigation loads from the ViewModel navigator position, while sequential processing calls the same load boundary with explicit indices supplied by the sequential session.
- Sequential media count is kept as a load-local value for the displayed title and saved-media metadata. It is published to the ViewModel only for manual navigation, where the navigator needs it to plan next/previous media actions.
- Split loading into preparation, original acquisition, preview decoding and result publication methods. The window still owns Avalonia presentation and staged-file lifetime; the media session remains responsible for cache and original-file acquisition.
- Sequential save verification continues to compare the loaded media against the exact post and media index supplied by the session; output naming, journal records, pause/resume and stop semantics are unchanged.
- When sequential processing completes or is stopped from the main panel, the window synchronizes the ViewModel navigator once from the currently loaded media. This preserves the correct selected post/media and next/previous navigation after sequential mode ends without mirroring the live traversal cursor on every step.
- No build, tests or CI were run. The branch remains isolated from `main`.


## Local Library controller refactoring — implementation progress

Working branch: `refactor/provider-contract`

### Completed implementation slices

- [x] Extracted `LocalLibraryState` to own the master/visible image collections, source identity, selected index, destinations and sort-in-progress state. The controller retains small compatibility accessors while call sites are migrated incrementally.
- [x] Extracted local directory enumeration into `LocalLibraryLoader`. It consumes the existing `StreamImageCatalog` and emits bounded batches (128 records by default); it does not know about Avalonia controls, tag filters or preview selection.
- [x] Extracted tag metadata hydration and filter delegation into `LocalLibraryFilter`. It reuses `LocalLibrarySearch` and the existing `ITagRepository`; no parallel matching implementation was introduced.
- [x] Kept positive and negative tag semantics unchanged: every non-empty included filter must match, and any excluded-filter match rejects the image. Local Browser partial-tag matching remains owned by `LocalLibrarySearch`.
- [x] Extracted file-sort execution and undo history into `LocalLibrarySortingService`. The presenter now coordinates the visible collection updates after sort/undo rather than owning the filesystem operation or undo stack.
- [x] Preserved the existing tag-editing components and Application use cases. Local tags are assigned/removed through `AssignTagsUseCase` / `RemoveTagsUseCase`; image selection rehydrates persisted assignments through the repository. The existing path identity freshness check remains in place so a replaced file is registered as a new asset.
- [x] Preserved SQLite repositories and existing tag-origin separation (Local vs Provider). No schema or persisted format changes were made.

### Deferred verification and remaining work

- [ ] Build and run tests — intentionally deferred at the user's request; the user will verify after the implementation pass.
- [ ] Verify manually that local tags survive closing and restarting the application, including a file whose contents changed while its path stayed the same.
- [ ] Verify combined positive/negative filters, clearing each filter set independently, and tag changes refreshing the visible result set.
- [ ] Review the remaining presenter methods for any cohesive workflow that should be extracted without creating another abstraction layer. UI event wiring, Avalonia bitmap handoff, selection and status rendering should remain in App.
- [ ] Update this section after user verification; do not mark runtime persistence or regression testing complete before that verification.

No build, tests or CI were run during this implementation pass.


## Large local PNG preview decode — 4194×6000 regression

- Reproduced the failure path from the reported dimensions: 4194×6000 is 25,164,000 pixels (about 25.2 MP), which exceeded the previous 16,777,216-pixel native-decode ceiling. When the PNG codec does not support the requested scaled decode, `SkiaBitmapDecoder` returned `InvalidScale` before producing a preview. The RGBA retry followed the same policy and therefore could not help.
- Increased the bounded native-decode ceiling to 32,000,000 pixels. This allows this 25.2 MP source to be decoded at native size and then resized to the existing preview target; the published preview remains limited by `MaximumPreviewPixels` (4,194,304 pixels) and the requested dimensions.
- This is a bounded compatibility fallback, not an unbounded full-resolution decode. A 4194×6000 32-bit working bitmap is approximately 96 MiB (before row-stride/alignment and temporary allocations), so peak memory during concurrent preview loads remains a consideration.
- [ ] Verify locally that Danbooru post 7388236 opens in Local Browser and that transparency/orientation remain correct.
- [ ] Build and run the focused `SkiaImagePreviewProviderTests` plus the full test suite when the user authorizes validation.
- No build, tests or CI were run for this change.


## Current image decode policy — December 2026

This section supersedes the historical 4096px/3072px viewer limits and the earlier 32,768px export / 256 MiB animation limits recorded above.

- Shared Application policy: maximum encoded width or height **10,000 px**; maximum single decoded BGRA working buffer **128 MiB**.
- Gallery thumbnails and Local Library previews retain their smaller 4,194,304-pixel output budget.
- Full-size viewer previews use a 16,777,216-pixel output budget to account for the Skia bitmap, provider-neutral pixel buffer and Avalonia presentation copy. Sources may be larger but are downscaled within the common 10,000px side limit.
- Conversion, compression, animation frames, duplicate hashing/review and retouch validate dimensions before allocating their image buffers. Pipelines with multiple full-frame buffers apply their own lower working-set/pixel budget.
- The full-size viewer no longer decodes originals with Avalonia's file decoder. App consumes `IImageFilePreviewDecoder`; Infrastructure implements it with SkiaSharp and returns Core `ImagePreview` data.
- 10,000 × 10,000 is a maximum side-length policy, not a guarantee that a 100 MP image is materialized as a full-size bitmap. Memory limits remain authoritative.
