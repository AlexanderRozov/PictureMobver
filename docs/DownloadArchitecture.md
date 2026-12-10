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

The current App project references Infrastructure directly and the queue is still called from window orchestration. That is a migration debt, not the desired boundary. Extract ports into Core/Application first, then move orchestration out of the windows in small functional commits.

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
