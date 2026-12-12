# Gallery Viewer Architecture Refactoring Plan

Branch: `feature/gallery-viewer-architecture`
Baseline: `main` at `c7ef764c530c7685be6c66381f3523d20936a36f`
Scope: C# only. Do not modify `main` directly or the Rust repository.

This is the active implementation plan. Work is incremental and follows the six stages below in order. Preserve existing provider behavior and the E-Hentai fixes already present in the baseline.

## Goals

- Move navigation and application decisions out of Avalonia windows.
- Make provider capabilities explicit and compiler-enforced.
- Separate deterministic HTML parsing from HTTP, throttling, caching and persistence.
- Introduce testable ViewModels and keep windows focused on presentation.
- Centralize object construction and keep Release Native AOT compatibility.
- Verify every provider through one shared contract suite.

## Baseline audit

- `GalleryViewerNavigator` already exists in `PictureMobver.Application` and is used by `GalleryImageViewerWindow`.
- The navigator has a dedicated Application test project; boundary and unknown-count coverage is being expanded before moving on.
- `GalleryImageViewerWindow` now delegates navigation and authoritative viewer state to Application ViewModels; it still owns Avalonia presentation, image decoding, save/convert and animation. Viewer media cache is supplied by DesktopComposition and disposed by the viewer.
- `IGallerySourceProvider` inherits the required indexed `IViewerMediaProvider` contract; resumable transfer, single-image download and archive completion are unified operations advertised through `ProviderCapabilities`.
- `DesktopComposition` owns shared gallery providers, catalog/preview pipeline, queue/journal, duplicate repository/scanner, media store and sequential downloader. MainWindow disposes the composition and its host-owned X/WebView provider on final close.
- E-Hentai, Wallhaven, Danbooru, Gelbooru, Zerochan and Pixiv response mapping now live in pure parser classes; transport, caching and provider orchestration remain in their providers.

## Follow-up UI architecture migration (2026-12-10)

The original ViewModel integration described in Stage 4 was subsequently simplified to the repository-wide Feature View + Feature Controller + Feature State convention:

- [x] Added App-layer `GalleryViewerController`; navigation intent and async transition sequencing are no longer exposed as Application ViewModel commands.
- [x] Added presentation-only `GalleryViewerState`; it contains only the state rendered by the viewer and has no media I/O or navigation policy.
- [x] Updated `GalleryImageViewerWindow` to forward button/keyboard intent to the controller and render the state projection.
- [x] Moved the viewer controller regression tests to `PictureMobver.App.Tests`; retained the pure navigator tests in `PictureMobver.Application.Tests`.
- [x] Removed the obsolete `GalleryViewerViewModel` and its Application tests.
- [x] Extract media-acquisition orchestration from the window into `GalleryViewerMediaSession`: provider media-count lookup (including unknown counts), local/provider original selection, staging via the Application acquisition service, retry/fallback, acquisition error classification, disk-cache pinning and prefetch cancellation/lifecycle.
- [x] Keep `GalleryImageViewerWindow` focused on staged-file presentation: image-header inspection, Avalonia bitmap decoding/ownership, animation, zoom, save/convert and sequential UI integration.
- [ ] Verify manual/sequential viewer lifecycle, unknown media counts, retry/failure rollback, save/convert and prefetch after the extraction; tests were authored but intentionally not run.

The media-load result is an App boundary contract because it describes the outcome of the window's media presentation pipeline; it is not a domain or provider contract.

## Ordered implementation plan

| Stage | Scope | Status |
|---|---|---|
| 1 | Pure `GalleryViewerNavigator` and navigation tests | [x] Invariants, boundary tests and Release CI verified; 19 Application tests passed |
| 2 | Explicit `IViewerMediaProvider` capability | [x] Compiler-enforced contract, provider migration, regression tests and Release CI verified |
| 3 | Provider response parsers | [x] Pure parsers and offline fixtures for E-Hentai, Wallhaven, Gelbooru, Danbooru, Zerochan and Pixiv; Release CI passed |
| 4 | ViewModels for viewer, queue and Download All | [x] Viewer, queue and Download All ViewModels integrated; Release CI verified |
| 5 | Single composition root | [x] Desktop services, provider settings, viewer cache and logging are composed/injected; shutdown ownership is explicit; Linux x64 Native AOT and Release CI passed |
| 6 | Provider contract tests | [x] Shared offline parameterized contract suite covers all 12 registered providers, including E-Hentai/Pixiv multi-image reads; Release CI and Native AOT passed |

## Stage 1 — GalleryViewerNavigator

- [x] Navigator state and step planning live in the Application layer, without Avalonia dependencies.
- [x] Add a dedicated `PictureMobver.Application.Tests` project and include it in the solution.
- [x] Cover single-image and multi-image galleries, previous/next transitions, unknown media counts, end-of-gallery probing, prefetch position and boundary behavior.
- [x] Preserve the current media index when a provider reports an unknown total; do not clamp it to zero.
- [x] Verify by source inspection that `GalleryImageViewerWindow` delegates next/previous decisions to `PlanNext` / `PlanPrevious` and gallery transitions to `TryMoveToGallery`.
- [x] Run the focused Application tests and the full solution test suite in Release CI.
- [x] Clamp post/media indices when bounds change; keep empty galleries inert even when media count is unknown.
- [x] Guard gallery transitions against zero/overflowing deltas and prevent Int32 overflow in prefetch/end-of-media calculations.
- [x] Verify single-image, multi-image and unknown-count navigation through deterministic Application tests.

**Exit criteria:** navigation behavior is verified without constructing Avalonia controls; the single-image and unknown-count cases cannot accidentally skip or invent a gallery transition.

## Stage 2 — IViewerMediaProvider

- [x] Make `IGallerySourceProvider` inherit the required `IViewerMediaProvider` contract, so the compiler requires every provider to implement indexed viewer access; single-image sources report a count of one and accept only index zero.
- [x] Remove the default viewer-read method from `IGallerySourceProvider`; extension methods require the explicit capability and fail clearly if it is missing.
- [x] Implement the capability in the shared booru base (including E-Hentai's indexed override), Pixiv, Wallhaven and both X providers.
- [x] Route viewer access through the explicit extension methods; keep E-Hentai's gallery-page resolver and Pixiv's page resolver intact.
- [x] Keep archive download and single-image download contracts separate; sequential downloading now delegates to the provider's appropriate download method.
- [x] Add Core tests for explicit indexed dispatch and single-image providers' count/index-zero behavior.
- [x] Add an Infrastructure reflection test requiring every concrete production gallery provider to implement the explicit capability.
- [x] Run focused and full test/build verification; Release CI confirms the compiler-enforced contract across all concrete providers.

**Exit criteria:** compiler-visible provider support, no hidden fallback behavior, no regression in existing provider URLs or archive downloads.

## Stage 3 — Parsers separate from providers

- [x] Confirmed `EHentaiHtmlParser` is a stateless parser with no HTTP, cache, throttle or file-system dependencies.
- [x] Exposed internals only to the Infrastructure test assembly; production visibility remains internal.
- [x] Added embedded saved HTML fixtures for search listing, gallery listing, image page and malformed markup.
- [x] Added offline tests for gallery metadata/title/thumbnail, search and gallery pagination, image candidate precedence, external-host filtering, bandwidth pages and unsafe URL rejection.
- [x] Extract Wallhaven JSON-to-post mapping into a pure parser and add saved JSON fixture tests for field mapping, ID validation and media-host allowlisting.
- [x] Extract Danbooru JSON-to-post mapping into a pure parser with fixture coverage for original-media and sample-only responses.
- [x] Extract Gelbooru HTML/JSON/XML and post-detail original-URL parsing into a pure response parser with saved HTML/JSON/XML fixtures.
- [x] Move Wallhaven API item mapping and metadata-field parsing into a pure JSON parser.
- [x] Extract Zerochan JSON item discovery and post mapping into a pure parser with an offline fixture.
- [x] Extract Pixiv illustration JSON mapping and preview-to-original URL candidate conversion into a pure parser with an offline fixture.
- [x] Confirm Safebooru reuses Gelbooru response parsing rather than maintaining a duplicate parser.
- [x] Run the complete offline parser suite and full solution Release CI on the combined extraction.

**Exit criteria:** met. Parser tests run offline without provider instances or HTTP clients.

## Stage 4 — ViewModels

- [x] Add an Avalonia-independent `GalleryViewerViewModel` in Application for current post, post/media indices, media count, loading state and status.
- [x] Add a small framework-independent `AsyncCommand` implementation with observable `CanExecute` updates.
- [x] Move next/previous navigation commands and unknown-count/out-of-range transition policy into the ViewModel.
- [x] Adapt `GalleryImageViewerWindow` to delegate navigation, current position, loading state and status to the ViewModel; keep image decoding, animation, cache and file presentation in the window for now.
- [x] Add Application tests for selected-post clamping, media/gallery transitions, unknown-count probing, transient-failure rollback and async loading state.
- [x] Add `GalleryQueueViewModel` as the desktop adapter for persisted queue items, counters, selection, queue mutations and retry/clear commands; route queue mutations and progress refresh through it.
- [x] Add `DownloadAllViewModel` for run/discovery flags, progress counters and toggle/pause/stop commands; the window delegates state and command intent to it while retaining platform-specific worker execution.
- [x] Run full Release CI; navigation, queue, Download All state and sequential-mode regression suites pass.

**Exit criteria:** met. Viewer navigation, queue state/mutations and Download All state/commands are independently represented and tested. The desktop host retains only platform-specific execution and presentation.

## Stage 5 — Unified composition

- [x] Keep provider creation, provider settings and logger creation in the explicit, reflection-free `DesktopComposition`.
- [x] Move local-folder source provider, image catalog and preview pipeline construction into the composition root.
- [x] Move gallery queue, outcome journal, duplicate-index repository, atomic media file store and sequential post downloader construction into the composition root.
- [x] Expose composed services as typed properties and inject them into `MainWindow`; no service container or runtime assembly scanning is introduced.
- [x] Remove duplicate service construction from MainWindow and feature windows; shared services, provider settings and viewer logger are injected from DesktopComposition. X/WebView provider remains an explicit host-owned boundary.
- [x] Define ownership and shutdown: MainWindow closes the modeless sequential viewer, disposes DesktopComposition and the host-owned X provider; each viewer owns and asynchronously disposes its viewer-scoped media cache.
- [x] Run Release build/test CI (265 passed, 7 skipped in run 218).
- [x] Run Linux x64 Native AOT publish in CI (run 218 succeeded; no IL2026/IL3050 warnings found in the job log).

**Exit criteria:** met. Desktop windows consume composed services and own only UI state/lifecycle; composition and logger creation are explicit, shutdown ownership is defined, and Linux x64 Native AOT publish succeeds.

## Stage 6 — Provider contract tests

- [x] Define a reusable parameterized contract suite for search, media count, indexed reads, unsupported single-image indices and cancellation.
- [x] Parameterize all 12 registered gallery providers with deterministic fake HTTP handlers and fixture-shaped responses; inject the X provider's HTTP client for offline media tests.
- [x] Cover E-Hentai and Pixiv multi-image indexed reading alongside the single-image providers.
- [x] Keep live network smoke tests opt-in via `PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1`; normal CI contract tests use only fake handlers.

**Exit criteria:** met. All registered providers have an explicit deterministic contract case; the shared suite verifies search, count, indexed read, cancellation and single-image index rejection. Multi-image sources are exercised at each valid index.

## Working rules

1. Work in the listed order. Do not start the next stage while the current stage has known failing tests or unresolved behavior.
2. One logical change per commit; update this document in the same commit.
3. Preserve E-Hentai fixes from the `main` baseline. Do not rewrite its working behavior while extracting boundaries.
4. Do not modify Rust or push changes to `main`.
5. Before every branch update, fetch the current branch HEAD and use an expected-SHA lease; never force-push.
6. Run focused tests after each stage and full tests/build at stage boundaries. Clearly record checks that could not be run.
7. No broad refactor or mass file splitting without a specific test-backed reason.

## Progress log

| Date | Change | Commit / verification |
|---|---|---|
| 2026-12-08 | Created this plan and a dedicated Application test project for the existing navigator | `190fb44bc284b9518556e344cb816cd2ff4fc48c` |
| 2026-12-08 | Fixed unknown media-count handling so indexed navigation preserves its current position | `1d3e3ffcbd332f8a3fc0d5125c2d3270bf30caba` |
| 2026-12-08 | Expanded navigator boundary coverage for empty galleries, final-gallery unknown-count probing, count normalization and end-of-gallery handling; confirmed window delegates navigation decisions to the navigator | test execution pending |
| 2026-12-08 | Enforced navigator index invariants, empty-gallery behavior and overflow-safe transitions/prefetch; added regression tests | committed; test execution pending | CI later exposed incorrect expected values in the new SetMediaCount theory; corrected the test cases to match the documented normalization semantics.
| 2026-12-08 | Replaced implicit viewer-read fallback with explicit indexed viewer contract; migrated booru, Pixiv, Wallhaven and X providers; added contract dispatch tests and corrected sequential single-image download to use its dedicated API | implementation committed; build/tests pending |
| 2026-12-08 | Added provider-wide reflection coverage and routed sequential downloads through provider-owned download APIs | build/tests pending |
| 2026-12-08 | Made the viewer contract a required base interface of every gallery provider; migrated all test doubles and updated E-Hentai interface-map coverage | build/tests pending |
| 2026-12-08 | Added embedded E-Hentai HTML fixtures and isolated parser regression tests; parser remains pure and internal to Infrastructure | test execution pending |
| 2026-12-08 | Fixed CI-discovered explicit viewer-contract omissions in Danbooru, Zerochan and Core test fakes | awaiting CI rerun |
| 2026-12-08 | Extracted Wallhaven API mapping into WallhavenJsonParser with offline JSON fixture coverage | CI pending |
| 2026-12-08 | Extracted Danbooru JSON mapping into DanbooruJsonParser with offline fixtures for original and preview-only posts | CI pending |
| 2026-12-08 | Extracted Gelbooru HTML, JSON, XML and post-detail URL parsing into GelbooruResponseParser; added offline fixtures and tests | CI pending |
| 2026-12-08 | Extracted Zerochan and Pixiv JSON post mapping into pure parsers; added offline fixtures for tag mapping, metadata and original URL candidates | CI pending |
| 2026-12-08 | Release CI passed on the combined parser extraction: 254 tests passed, 7 skipped; build and all test projects succeeded | verified in run 193 |
| 2026-12-08 | Added GalleryViewerViewModel and AsyncCommand; migrated viewer navigation, current position and status/loading state from window-owned navigator to the Application ViewModel | implementation committed; CI pending |
| 2026-12-08 | Added GalleryQueueViewModel and DownloadAllViewModel; queue mutations/counters and Download All state/progress/commands now have dedicated ViewModel owners | verified in Release CI run 204: 262 passed, 7 skipped |
| 2026-12-08 | Centralized desktop services in DesktopComposition: local source/catalog/preview, gallery queue and outcome journal, duplicate repository/scanner, atomic media store, sequential post downloader; injected shared duplicate services into Duplicate Finder | Release CI run 204 passed |
| 2026-12-08 | Removed duplicate infrastructure construction from MainWindow; source provider, catalog, preview pipeline, duplicate repository, queue, outcome journal, media file store and sequential downloader now come from the shared DesktopComposition instance | Release CI run 211 passed: 265 tests, 7 skipped |
| 2026-12-08 | Moved viewer disk-cache creation into a DesktopComposition factory; the viewer owns and asynchronously disposes its cache, while MainWindow owns the externally supplied X/WebView provider | Release CI run 212 passed |
| 2026-12-08 | Moved provider-settings store and viewer logger creation behind DesktopComposition; windows receive composed services and MainWindow explicitly owns the externally hosted X provider | Release CI run 218 passed |
| 2026-12-08 | Added a Linux x64 Native AOT publish gate to CI; removed redundant ILCompiler package references from App and test projects | run 218 passed: Linux x64 AOT publish succeeded; 265 tests passed, 7 skipped; no IL2026/IL3050 warnings |
| 2026-12-08 | Removed the remaining explicit ILCompiler package reference from Infrastructure.Tests; SDK-provided AOT compiler resolution is now consistent across the solution | verified by successful Native AOT run 218 |
| 2026-12-08 | Added the shared offline contract suite for all 12 gallery providers, including E-Hentai/Pixiv multi-image paths; made X media HTTP injectable for deterministic tests | Release CI run 225 passed: 301 tests, 7 skipped; Native AOT publish succeeded |
| 2026-12-08 | Corrected navigator theory expectations, resumable fake cancellation timing, parser title fixture and stale test expectations discovered by the first full run | verified by run 226: Release build, Linux x64 Native AOT publish and all tests succeeded; 301 passed, 7 skipped |
| 2026-12-08 | Final provider-contract verification and architecture plan completion | run 226 passed; commit `c6bdae54f3e431aacf9634e65251a86f5b3236f6` |

| 2026-12-12 | Audited App viewer-controller boundaries; kept navigation policy in the Application navigator and UI state in the App state projection. Made all cancellation exceptions preserve cancellation semantics and added a regression test for viewer-owned cancellation. | implementation committed; local build/test execution pending |
| 2026-12-12 | Fixed viewer-load cancellation cleanup: clear partially published media state, dispose an unpublished preview bitmap, stop animation playback and delete only uncached staged files; cleanup failures are logged without masking cancellation. | implementation committed; build/tests pending |

| 2026-12-12 | Extracted shutdown-step isolation into a testable helper; added regressions proving staged-file cleanup failures and synchronous disposal exceptions do not block later bitmap, animation-player and media-session cleanup. | implementation committed; local build/test execution pending |
| 2026-12-12 | Made window shutdown best-effort and failure-isolated: each cancellation, wait, staged-file deletion, bitmap/player disposal and media-session disposal is attempted independently; failures are logged and do not skip later cleanup. | implementation committed; local build/test execution pending |
| 2026-12-12 | Hardened viewer shutdown ownership: detach animation UI events before asynchronous close cleanup, reject and dispose late frames, and clear `Image.Source` before disposing the displayed bitmap. | implementation committed; local build/test execution pending |
| 2026-12-12 | Hardened animated viewer playback against stale asynchronous work: superseded loads are rejected by generation, stopped frame decodes cannot publish or mutate a replacement animation, stale decode failures are ignored, and Stop resets the frame-loading gate. Added a regression test for overlapping animation loads. | implementation committed; local build/test execution pending |
