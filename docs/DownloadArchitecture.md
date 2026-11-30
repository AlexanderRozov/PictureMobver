# Download subsystem architecture

The gallery download pipeline is provider-neutral. A source adapter owns site-specific API behavior; the shared queue and transfer engine own scheduling, persistence, recovery and file integrity.

## Layers

- **Gallery provider** (`IGallerySourceProvider`): search, tags, preview streams and canonical post metadata.
- **Resumable media adapter** (`IResumableGalleryDownloadProvider`, optional): authenticated media request creation, byte-range requests, validators and the final file name. This is separate from search pagination because sites frequently use different APIs/CDNs for those operations.
- **Transfer engine** (`ResumableMediaTransferService`): stable partial files, sidecar checkpoints, Range validation, streaming, progress, final size validation and atomic rename.
- **Queue** (`GalleryDownloadQueue`): SQLite-backed state, duplicate keys, retry/recovery, SHA-256 content deduplication, provider/global concurrency budgets and queue order.
- **Disposable preview cache** (`WeightedLruCache`): byte-weighted in-memory cache for thumbnails and previews.

## Download state and recovery

A queue item is uniquely identified by `(source_id, post_id)`. Its state is persisted independently of the UI:

`Pending -> Downloading -> Completed`

Failures are classified as `Failed` (retryable/manual retry) or `Unavailable` (permanent missing media such as HTTP 404).

On process startup:
- `Downloading` entries are recovered as `Pending`.
- `Completed` entries are retained only while their recorded output still exists.
- stale content-hash entries are removed.
- the selected queue ordering is restored from SQLite.

A completed original is never an LRU candidate. Clearing a queue entry does not delete its downloaded file. The existing duplicate-content index is independent of queue ordering.

## Resumable transfer protocol

The shared transfer engine writes to a stable `destination.ext.part` path and stores provider-independent metadata in `destination.ext.part.json`.

- The partial file is flushed at 4 MiB intervals and at cancellation/error boundaries.
- The sidecar is replaced atomically.
- A restart uses the actual partial-file length as the byte offset.
- Resume is attempted only when the checkpoint matches source, post ID and URL and includes a strong ETag or Last-Modified validator. Weak ETags are not used for If-Range.
- The provider sends `Range: bytes=<offset>-` and `If-Range` when a validator exists.
- The engine appends only when the response is `206 Partial Content`, its Content-Range starts at the exact requested offset, and the validator matches.
- If the server returns `200 OK`, it ignored the range; the old partial is discarded and that full response is consumed from byte zero.
- If the range or validator is inconsistent, the partial is discarded and a fresh request is made. A partial response is never appended speculatively.
- If a server has no stable validator or does not support Range, that one file safely restarts from zero. Other completed queue items remain untouched.
- The final file is moved into place only after transfer completion and expected-length validation. The queue then calculates SHA-256 and commits `Completed`.

This is best-effort byte-level resume constrained by the remote server's HTTP behavior. Queue-level resume is always available; byte-level resume requires a stable validator and correct Range support.

## Gallery thumbnail prefetch

Thumbnail acquisition is a gallery-wide background pipeline, separate from tile realization:

- Once search results are assembled, the app starts prefetching immediately and returns control to the UI.
- The pipeline processes the complete result set in bounded batches of 80 with up to 8 concurrent requests; it does not wait for the user to scroll.
- The search-scoped cancellation token is created when a search starts and remains active after results are assembled. It is cancelled only when a newer search replaces the gallery or the window closes.
- Batch loading and viewport restoration share that token. Restoring visible tiles must never cancel the background prefetch.
- A generation guard prevents a previous search from advancing the new search's cursor or clearing its running state.
- Progress counts each gallery item only once; restoring an LRU-evicted bitmap does not inflate the completed count.
- The virtualized viewport controls only which decoded bitmaps should be resident. It is not the source of truth for whether a thumbnail should be fetched.
- The 64 MiB compressed-byte cache and 128 MiB decoded-bitmap LRU continue to bound memory. Evicted tiles can be restored when they become visible.

## Cache and LRU policy

The gallery uses two separate in-memory budgets:
- compressed thumbnail/preview response bytes: 64 MiB weighted LRU; entries above 512 KiB are not admitted;
- decoded Avalonia thumbnail bitmaps: 128 MiB weighted LRU, weighted by estimated decoded pixel memory (width × height × 4).

A cache hit moves the entry to the most-recently-used end. New entries evict least-recently-used entries until the relevant byte budget is satisfied. The viewport keeps a small window of bitmap entries warm; when the user scrolls back, evicted tiles are decoded again from the compressed-byte cache or fetched if those bytes were also evicted.

LRU is intentionally limited to disposable derived data:
- thumbnail and preview response bytes: **LRU-evictable**;
- decoded gallery tile bitmaps: **LRU-evictable**, rehydrated as the viewport moves;
- decoded image previews: bounded cache in the existing preview decorator;
- `.part` files and their checkpoints: **not LRU-evictable** while a queue item is pending/downloading;
- completed user originals: **never LRU-evictable**;
- SQLite queue state and SHA-256 index: **never cache-evicted**.

A future disk thumbnail cache should have its own quota and access-time index. It must not share eviction policy with downloads or user output.

## Scheduling and order

The persistent queue and the page-based "Download all" workflow both route Booru/Danbooru media through the same resumable transfer engine. Download all persists its current search/page session, skips completed output files (including reduced-quality sample files and gallery directories), and resumes a current .part file when the provider can validate a byte range. The two UI workflows are prevented from running simultaneously so they cannot race on the same output or partial file.

The persistent queue's application-wide file-transfer ceiling remains three active downloads, regardless of how many providers are registered. Provider request budgets remain separate so search/thumbnail API traffic can be throttled independently. Download all retains its own per-source lane limits and adaptive back-off.

Queue order is persisted:
- Oldest first
- Newest first (reverse enqueue order, useful to start from the end of a gallery result set)
- Post ID ascending
- Post ID descending

The order affects only pending items. It never changes completed files or re-adds them to the queue.

## Adding another site

A new site can implement only `IGallerySourceProvider` and use the legacy non-resumable fallback. For resumable support, implement `IResumableGalleryDownloadProvider`:

1. `GetDownloadFileName` must return a deterministic safe file name for the post.
2. `OpenDownloadAsync` must preserve that site's authentication, headers, cookies, CDN routing and rate-limit behavior.
3. For nonzero offsets, it should send Range and If-Range as requested.
4. Return the actual HTTP status, Content-Length, Content-Range start/total, ETag and Last-Modified in `GalleryMediaResponse`. Do not claim a range was accepted unless the server actually returned a valid partial response.
5. `DownloadResumableAsync` should normally delegate to `ResumableMediaTransferService`. A site with special original/sample fallback can override it and invoke the base transfer for each candidate URL.
6. Providers serving HTML pages, archives, or generated multi-file output can set `SupportsResumableTransfer` to false and retain their specialized download implementation until they expose a suitable byte-stream contract.

The provider adapter must not implement its own queue, retry loop, cache eviction, or completion database. Those are shared responsibilities.