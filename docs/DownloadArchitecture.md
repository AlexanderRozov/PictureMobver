# Download subsystem architecture

## Current state and migration target

The downloader currently has three orchestration paths:

- **Persistent queue:** SQLite state and the shared resumable transfer service, scheduled by the queue.
- **Download all:** a separate search/discovery session with its own persisted state and retry/status handling.
- **Sequential viewer:** `GalleryViewerSequentialSession` owns post/media traversal, cursor progression, pause/stop, counters and outcome journaling. `GalleryImageViewerWindow` supplies the UI-bound load/save callback; staged-file and preview behavior remain in the viewer/media session.

These paths are not yet one engine. The goal is to converge them incrementally without replacing working providers or increasing the three-download concurrency limit.

## Target dependency boundaries

```
App (views + composition root)
        |
Application (use cases, coordinator, retry policy)
        |
Core (identity, immutable media models, ports)
        ^
Infrastructure (HTTP adapters, file store, SQLite, codecs)
```

- **Core:** stable identity and immutable contracts only. No Avalonia, SkiaSharp, HttpClient, SQLite or filesystem policy.
- **Application:** owns the download use case, per-item orchestration, retry classification, candidate selection, and result reporting. It depends on Core ports, not concrete Infrastructure classes.
- **Infrastructure:** implements provider adapters, HTTP transport, streaming file writes, validation, SQLite repositories and image codecs.
- **App:** invokes application use cases and renders state. It may reference Infrastructure only in the composition root to construct implementations; window code must not own HTTP, retry, persistence or file-finalization policy.

The App project references Infrastructure for desktop composition, but concrete providers and repositories are now created there through explicit DI registrations. Feature presenters consume Application contracts; remaining presenter-owned orchestration is tracked in [issue #28](https://github.com/AlexanderRozov/PictureMobver/issues/28). Continue moving workflow policy behind Application ports without moving Avalonia controls or dispatch into Application.

## One item, one immutable identity

The target pipeline passes an immutable `LoadedMedia` value between stages. It must capture:

- source ID and post ID;
- gallery media index;
- selected media candidate and whether it is original or reduced/sample;
- staging/final file path;
- byte length and SHA-256;
- detected extension and verification timestamp.

No save operation may read `_posts[_index]`, `_currentMediaIndex` or encoded bytes from mutable viewer fields after a network await. The item identity is captured before work begins and carried through completion.

## Fetch, save and display are independent stages

1. **Resolve plan:** a provider returns ordered media candidates with URL, referer and original/sample classification. The shared engine chooses a candidate; providers supply site-specific metadata only.
2. **Fetch:** the Sequential viewer now streams the response directly into an isolated `.part` stage file through `IMediaFileStore`. It computes SHA-256 and byte length incrementally, flushes to disk, and re-reads the stage to verify both values. Static images remain file-backed; animated GIF/WebP are buffered only after file-stream metadata confirms multiple frames. The persistent queue and Download all still need to converge on this port.
3. **Validate:** check HTTP status, content type, nonempty body, supported image signature and known length. A successful HTTP response is not proof of a valid image.
4. **Save:** the Sequential viewer copies the stage through a same-directory `.part`, verifies its length and SHA-256 again, then atomically moves it into a collision-safe destination. Never replace or truncate a valid destination with a partial file; reuse an existing file only after matching both length and hash.
5. **Display:** decode from the saved file independently, on a worker thread and at a bounded size. Decode failure updates the viewer status but does not undo a verified save.

Sequential must advance only after save completion and a durable per-item outcome has been recorded. A display failure is not a download failure.

## Shared failure taxonomy

A single `DownloadFailureClassifier` is the policy source for Sequential, Download all and the persistent queue:

| Category | Examples | Policy |
| --- | --- | --- |
| `Transient` | connection reset, timeout, truncated body, HTTP 408/5xx | bounded retry with backoff |
| `RateLimited` | HTTP 429 or provider throttle with Retry-After | pause the affected provider until the requested time |
| `Missing` | HTTP 404/410 | do not retry the same candidate; try the next candidate if present |
| `Rejected` | 401/403, challenge page, invalid signature, unsupported media | no blind retry; report provider/auth/media failure |
| `LocalIo` | disk full, permission denied, path too long | do not reduce network concurrency; surface local destination failure |

Retry policy is centralized and consumes classifier output. It must not retry every exception indiscriminately. `GalleryMediaResponse` carries both Retry-After delta and date values so the policy can honor either form.

## Durable outcomes and integrity

The shared SQLite database now includes `gallery_download_outcomes`, keyed by source, post and media index. It records exactly three outcome values:

- `success`
- `failed`
- `reduced`

For successful and reduced outputs, the journal independently computes and stores SHA-256, byte length, output path and `checked_at_utc` (UTC). Directory outputs, including E-Hentai archives, use a deterministic aggregate hash over sorted relative file paths and file contents. Failed outcomes retain the error but do not claim a file hash or length. The persistent queue, Download all and sequential viewer write to this journal; the queue's existing operational state remains separate.

A sample is never silently treated as an original. Offer an explicit upgrade action when a better candidate becomes available.

Duplicate detection must not delete a newly downloaded file or recursively delete its gallery directory. Keep both paths or record an explicit duplicate relationship; any cleanup must be a separate user-confirmed quarantine/trash operation.

## Deterministic HTTP test harness

All HTTP behavior must be testable without public websites. Provider tests use an injected `HttpMessageHandler` or local loopback server and cover:

- large streamed bodies without eager buffering;
- slow response bodies;
- connection interruption after partial bytes;
- HTTP 404 and 410;
- HTML/JSON challenge responses with a successful status;
- HTTP 429 with both Retry-After formats;
- HTTP 5xx and provider-specific 509;
- servers that ignore Range and return 200;
- invalid Content-Range / changed ETag;
- cancellation and destination write failures.

The test harness must be deterministic, fast, offline and reusable by every provider adapter. Live provider tests remain opt-in and are not substitutes for these tests.

## E-Hentai adapter

E-Hentai is an HTML gallery provider, not a Booru provider. Its current inheritance from `BooruGalleryProviderBase` is a known design debt. Move common HTTP primitives to a neutral adapter base or injected HTTP transport; do not make E-Hentai inherit booru API semantics.

The E-Hentai adapter now has quota-page detection for 509/bandwidth placeholder HTML, treats HTTP 509 as rate-limited, uses concurrent search-page URL state, and maintains O(1) viewer-page membership. Archive resume indexes existing numbered files once instead of rescanning the directory for every image, deduplicates image-page URLs across gallery pages, flushes completed image files to disk, and checkpoints the manifest in batches and at page boundaries. Offline tests cover paginated search parsing, 509 placeholder rejection and a 5,000-image completed archive. Remaining work is to verify alternate image-server fallback and original-versus-sample resolution against additional saved HTML fixtures.

Use one tested parser for gallery pages, image pages, pagination and full-image URL extraction. Avoid regular-expression parsing scattered across the provider.

## Incremental migration order

1. Build the offline HTTP test harness and lock down current transfer behavior.
2. Introduce immutable media identity and separate fetch/save/display.
3. Add the shared failure classifier and Retry-After-aware retry policy.
4. Persist per-item outcomes in SQLite and migrate Download all / Sequential to it.
5. Add file hash/length verification and atomic finalization to all download paths.
6. Fix and test E-Hentai independently.
7. Only after these are stable, consolidate provider capabilities and move all orchestration behind Application use cases.

## Application ownership migration

The remaining orchestration follow-up is tracked in [issue #28](https://github.com/AlexanderRozov/PictureMobver/issues/28).

The target is deliberately **three workflow coordinators over a shared item-transfer path**, not one universal downloader:

- Persistent queue: durable scheduling and recovery remain queue-specific.
- Download All: discovery-driven bounded workers and resumable session remain Download-All-specific.
- Sequential: viewer-selected traversal and pause/stop remain sequential-specific.

Application owns workflow state transitions, scheduling policy, retry/backoff decisions, and progress contracts. Infrastructure owns SQLite, HTTP/provider transport, hashing, file writes, and image codecs. App owns Avalonia controls, dialogs, dispatching, bitmap lifetime, and view rendering. Existing persisted data and user-visible behavior are compatibility constraints.

The migration is incremental. A workflow is not considered migrated merely because its code has been moved to another file or split into partial classes; its Application entry point must be usable without Avalonia types or concrete Infrastructure classes.

## Sequential workflow extraction — first migration slice

The sequential session has been moved from `PictureMobver.App` to `PictureMobver.Application`:

- `GallerySequentialSession` owns traversal, pause/resume/stop, cursor progression, counters and per-item outcome recording.
- `GallerySequentialProgress` is an immutable progress snapshot. The viewer marshals notifications to the Avalonia UI thread.
- `IGallerySequentialOutcomeRecorder` is the Application port. The SQLite-backed `GalleryDownloadOutcomeJournal` implements it in Infrastructure.
- `GallerySequentialMediaResult` is the Application contract returned by the host-supplied media-processing operation.

The viewer still owns loading/saving and bitmap presentation because those operations currently use viewer-scoped media state and Avalonia UI behavior. The session no longer receives a UI status callback and no longer depends on Infrastructure.

**Verification:** statically inspected the changed call sites and dependency direction. Build/tests/CI have not been run; runtime behavior remains pending user verification.

The one-post retry executor used by Download All now lives in Application as `GalleryPostDownloadService`. It consumes the Core provider port and Application failure/result contracts; provider transport and file operations remain in Infrastructure. The persistent queue still has its own retry/transfer path, so the shared item-level pipeline is not yet complete.


## Download All coordinator extraction

The discovery-driven Download All worker pipeline is now owned by Application's `DownloadAllCoordinator` / `DownloadAllRun`:

- bounded channel, worker lifecycle, cancellation, page/image limits and progress counters;
- per-source concurrency gates and adaptive lane back-off;
- extension allow/ignore policy and target duplicate tracking;
- shared `GalleryPostDownloadService` retry path and normalized outcome recording;
- immutable item, lane and progress events for the App presenter.

App remains the adapter between live gallery discovery and the coordinator. It supplies the current local-file lookup result and updates Avalonia preview state/local index from coordinator events. Failure log file access is provided by Infrastructure through `IDownloadAllFailureLog`. The settings dialog and user interaction remain in App; settings/session persistence is behind the Application store port and implemented by Infrastructure.

Focused coordinator tests were added for success, duplicate suppression and extension filtering. They have not been executed; no build or CI was run.


Download All persisted settings and resumable-session contracts now live in Application. Infrastructure's `JsonDownloadAllSettingsStore` implements `IDownloadAllSettingsStore` with source-generated JSON metadata and retains the previous AppData file path and property shape. The App still owns the settings dialog and user interaction, while persistence is behind the Application port. A round-trip persistence test was added but not executed.


## Persistent queue processor extraction

Queue worker orchestration now lives in Application's `GalleryDownloadQueueProcessor`. It owns worker scheduling, retry/backoff, per-source adaptive gates, the application-wide three-download cap, and outcome/progress reporting. It uses Application ports for queue state, hashing and outcome recording.

Queue item/status/order/snapshot contracts and queue persistence/state/hash ports now live in Application. Infrastructure's `GalleryDownloadQueue` implements the queue API/state ports and retains SQLite persistence, legacy JSON import, local-file inspection and hash-index storage. The App's `GalleryQueueViewModel` and `GalleryController` consume the Application `IGalleryDownloadQueue` contract instead of the concrete Infrastructure queue.

The queue Infrastructure class has been reduced from approximately 1,041 to 771 lines. This extraction is not runtime-verified; existing integration tests were not run.


## Browser session and local file index boundaries

The browser session DTO and `IGalleryBrowserSessionStore` are Application contracts; Infrastructure's source-generated JSON store preserves the previous AppData path and schema. Local file metadata and `ILocalGalleryFileIndex` / factory ports also live in Application. Infrastructure owns file enumeration, image-header checks, sample/original selection and stale-path validation. The GalleryController and preview model now use those abstractions rather than an App-owned filesystem index.


## Thumbnail batch coordinator

Application's `GalleryThumbnailCoordinator` now owns the bounded thumbnail batch channel, worker concurrency and retry loop. App supplies a provider-neutral post loader and UI publication callbacks; Avalonia viewport measurement, priority selection, pause gate, bitmap creation and LRU caches remain in App. This removes the worker/channel/retry implementation from the GalleryController partial without moving UI types into Application.


## Sequential viewer media workflow

Sequential traversal, pause/stop and outcome aggregation are Application-owned by `GallerySequentialSession`. Per-item acquisition/retry/fallback/staging now lives in `GalleryViewerMediaAcquisitionService`; identity verification and load/save sequencing live in `GallerySequentialMediaProcessor`. Both use the shared download failure taxonomy, while staged file I/O remains behind `IMediaFileStore`. The App viewer retains cache residency/prefetch integration, decode, animation, bitmap lifetime and save-format presentation. Sequential tests were moved to the Application test project and processor tests were added; they were not run.


## Gallery presenter dependencies and local tags

Gallery local tag lookup/import/assignment/removal and suggestion policy are coordinated by Application's `GalleryLocalTagService` over Core media/tag ports and Application use cases. The Avalonia presenter renders the returned tag snapshot and handles input events only.

`GalleryController` no longer receives `DesktopComposition`; the desktop root creates a feature-scoped `GalleryControllerServices` contract and passes it to the presenter. The Gallery partials no longer reach through a global composition object for infrastructure or application services.


## Thumbnail scheduler and acquisition

Application now owns viewport index planning/overscan, visible-item promotion, the resumable background cursor and bounded preview HTTP acquisition. `GalleryThumbnailScheduler` works with index/state DTOs; `GalleryThumbnailAcquisitionService` validates HTTPS URLs, enforces the 4 MiB response bound, rejects HTML/JSON bodies and reports provider gate outcomes. App supplies viewport geometry, owns bitmap/encoded-byte caches and decodes with Skia. The bounded worker/retry pool remains in `GalleryThumbnailCoordinator`.


## Browser session coordinator

Application's `GalleryBrowserSessionCoordinator` restores and captures the persisted browser session, rebuilds immutable search criteria and normalizes persisted page, scroll, thumbnail cursor, concurrency and counter values. The presenter supplies and applies UI values; Infrastructure retains the source-generated JSON store and existing file format.


## Browser navigation state

`GalleryBrowserNavigationState` owns the selected source IDs, current page and has-more transition. Source selection changes reset pagination; browser-session and Download All restores replace the selected source set; a new search can preserve or reset the current page; search outcomes update the page/has-more snapshot; page advancement is guarded by the previous outcome. The App presenter resolves source IDs to provider instances and renders controls/status only. This state is in-memory and does not change the persisted browser-session JSON shape.
