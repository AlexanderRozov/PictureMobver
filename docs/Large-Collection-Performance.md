# Large-collection performance and reliability scenarios

This document is the repeatable manual performance protocol for issue #29. It deliberately measures the desktop application and real filesystem/provider paths; unit tests alone cannot establish UI virtualization, disk I/O or memory behavior.

## Current bounded-work contract

| Stage | Current bound | Cancellation / backpressure |
| --- | ---: | --- |
| Local folder enumeration | 128 ImageFileRecord values per batch | LocalLibraryLoader.ReadBatchesAsync receives the scan token; a new scan cancels the previous scan. |
| Local tag metadata hydration | One 128-record batch in flight | The scan awaits hydration before requesting the next batch. A canceled scan stops the repository request and suppresses stale UI publication. |
| Gallery thumbnail input batch | 32 posts | The browser scheduler creates bounded batches and promotes at most 24 visible/overscan items in each batch. |
| Gallery thumbnail workers | 1–8, controlled by the existing setting | A bounded channel has capacity 2 × concurrency; producer waits when full. Cancellation completes the producer and stops consumers. |
| Gallery preview HTTP response | 4 MiB maximum | Application acquisition validates HTTPS and rejects HTML/JSON payloads; cancellation flows to the provider request. |
| Gallery thumbnail encoded-byte cache | 64 MiB | Byte-budgeted LRU. |
| Gallery thumbnail bitmap cache | 128 MiB | Byte-budgeted LRU; bitmap creation/publication is awaited by each worker, so UI delivery cannot outrun worker concurrency. |
| Local preview decode | 2 concurrent decodes | Preview selection cancels stale work; adjacent prefetch is limited to the immediate neighbors. |
| Persistent gallery downloads | 3 active transfers | Existing queue pause/retry/persistence behavior remains queue-owned; this issue does not raise the cap. |
| Duplicate scan hashing | User-selected concurrency, 1–32 | Explicit scan only; cancellation retains completed hashes but does not publish a partial result as the last completed scan. |

These are implementation limits, not machine-independent performance guarantees. Do not increase them without comparing measured throughput, memory and I/O on representative hardware.

## Repeatable datasets

Prepare three local image folders with the following counts:

- **S:** 10,000 files, mixed JPEG/PNG/WebP, with a representative range of dimensions.
- **M:** 50,000 files, same format mix, including a small number of large images.
- **L:** 100,000 files, same format mix, distributed across at least three directory levels.

Keep the dataset unchanged between runs. Record total bytes, file count, directory depth, format distribution, and whether the OS file cache is warm. Do not use duplicate files created by hard links as the only large dataset: that does not represent normal disk reads.

For gallery tests, use a provider/search fixture or a saved provider response that deterministically yields at least 10,000 distinct posts. Record provider, query, result count, preview URL availability and whether previews are already in the local cache. Do not use a live website as the only reproducible test.

## Measurements

Record these values for every run:

- Time from opening the view to the first interactive result batch.
- Time to the first visible thumbnail/preview.
- Time to finish enumeration and, separately, metadata hydration.
- Scroll stutter: number of visible items updated late or blank after each fixed scroll step.
- Peak process Private Bytes / Working Set.
- .NET GC heap size, allocation rate and ThreadPool queue length.
- Disk read/write bytes and operations during scan, preview hydration and scrolling.
- Thumbnail throughput (successful thumbnails per second), failures and remaining count.
- Cancellation latency and whether any stale result is published after cancellation.

On Windows, use Performance Monitor for the application process counters Private Bytes, Working Set - Private, IO Read Bytes/sec and IO Write Bytes/sec. Use dotnet-counters monitor --process-id <pid> System.Runtime for GC heap size, allocation rate, CPU usage and ThreadPool queue length. Capture the same counters for every run.

Run each scenario three times. Report median and worst run; state whether each run used a cold or warm filesystem/cache. Do not compare runs with different image datasets, preview-cache states or concurrency settings.

## Scenario A — Local Library startup and scan

1. Start the application with no Local Library view open.
2. Open dataset S, then M, then L; do not run duplicate detection.
3. Record first batch visibility, first selected preview, scan completion and tag-metadata hydration completion separately.
4. Scroll to the beginning, middle and end after each scan.
5. Repeat with a tag query and with positive + negative tag filters.
6. Cancel a scan by selecting another source, then start a new scan. Verify the old scan does not append records or overwrite status after cancellation.

Expected invariants:

- Enumeration remains incremental; the UI does not wait for a full directory walk before showing the first batch.
- Metadata hydration has at most one 128-record batch in flight.
- The ListBox remains virtualized; realized visual elements track the viewport rather than total result count.
- Preview decoding remains bounded and stale selections do not replace the current preview.
- Tag assignments remain available after scan completion and after application restart.

## Scenario B — Gallery search and thumbnail viewport

1. Search a deterministic result set above 10,000 posts.
2. With background thumbnails disabled, verify only visible and overscan thumbnails are requested as the user scrolls.
3. Scroll in fixed viewport-sized steps through the first, middle and final portions of the result set.
4. Repeat with background thumbnails enabled and the existing concurrency setting unchanged.
5. Pause and resume thumbnail work; then start another search while work is active.
6. Repeat with the explicit large-result override enabled.

Expected invariants:

- Search-result collection completes independently of thumbnail loading.
- The virtualized panel realizes only visible and nearby tiles.
- A viewport change prioritizes visible/overscan work without creating a second thumbnail producer.
- The 32-item batch, bounded worker channel and byte-budgeted caches remain in force.
- Canceling/replacing a search prevents stale thumbnails from being published into the new result set.
- Large-result suppression remains opt-out only through the existing explicit user override.

## Scenario C — Persistent download queue

1. Enqueue at least 10,000 deterministic posts from an offline provider fixture.
2. Start processing and record active transfers, throughput, memory and disk I/O.
3. Pause while transfers are active, close/reopen the application, and restore the queue.
4. Resume, then retry only failed/transient items.
5. Verify completed items remain completed and no duplicate queue workflow is created.

Expected invariants:

- Active persistent-queue transfers never exceed three.
- Pause/restart preserves queue order and durable item state.
- Cancellation returns in-flight work to a recoverable pending state.
- Retry classification remains unchanged; permanent missing/rejected/local-I/O failures are not blindly retried.

## Scenario D — Multi-root duplicate index

1. Add three persistent roots, including overlapping parent/child folders.
2. Run a normal scan, then run it again without changing files.
3. Move a file, modify a file without changing its length where practical, and remove a file.
4. Run a normal scan and then a forced rescan; compare the cached and recomputed outcomes.
5. Cancel a scan while hashing and verify the last completed result snapshot remains available.
6. Confirm exact SHA-256 groups and visual pHash/dHash groups are shown as distinct categories.

Expected invariants:

- Duplicate scanning is user-initiated only.
- Overlapping roots do not count the same path twice.
- Cached hashes are reused only when the indexed file metadata still matches.
- A canceled scan does not replace the last completed result set.
- No duplicate is deleted or moved automatically.

## Results template

| Dataset / scenario | Run | First visible | Completion | Peak Private Bytes | Disk read/write | Throughput | Notes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Local Library S/M/L | 1–3 | | | | | | |
| Gallery 10k+ | 1–3 | | | | | | |
| Queue 10k+ | 1–3 | | | | | | |
| Duplicate roots | 1–3 | | | | | | |

Attach the raw counter logs and note CPU, RAM, storage type, OS version, app build/commit, cache state and concurrency settings. A scenario is not marked performance-verified until these measurements have been captured on a real desktop run.
## Persistent multi-root local-library indexing — evaluation

The existing persistent duplicate index is not a persistent Local Library catalog. It stores user-selected duplicate-scan roots, per-file exact/visual hashes and the last completed duplicate result. The selected Gallery destination index is also separate: it is rebuilt from one top-level directory and retains only current path/size/sample metadata in memory. Local Library source enumeration still walks the selected tree on every scan.

### Recommendation

Do not turn the duplicate-finder hash database into the Local Library catalog. Their lifetimes and semantics differ: duplicate roots are explicit opt-in scan scopes, while Local Library roots represent browsable collections and need fast startup, filters, tags and file lifecycle reconciliation.

A future persistent Local Library index should use separate SQLite tables:

- library roots: normalized root path, stable root ID, added timestamp, last successful scan timestamp and scan generation;
- library assets: root ID, normalized path, relative path, size, last-write timestamp, detected format/dimensions and availability state;
- optional stable filesystem identity: volume/device plus file ID/inode where the platform exposes it;
- optional content hash: populated lazily or during an explicit duplicate scan, not required for first paint.

### Reconciliation rules

- A scan is staged by generation. New/changed entries are upserted into the active generation; rows are not marked missing until that root's enumeration completes successfully.
- On successful completion, unseen rows from that root become missing and can be removed from the active view without deleting originals or tag history.
- On cancellation or I/O failure, do not prune unseen rows and do not replace the last completed root snapshot.
- A moved file can be recognized by stable filesystem identity when available. If unavailable, treat it as a new path until a content hash or explicit user reconciliation proves identity; never silently merge two assets based only on filename/size.
- Multiple roots may overlap. A canonical path should have one catalog asset with root-membership records, so rescanning a parent and child does not duplicate visible assets.
- Root removal should detach that root membership; it must not delete source files or erase tag assignments while another root still references the asset.
- Re-scan is cancellable per root, bounded in metadata batches, and reports discovered/added/changed/missing/error counts separately.

### Migration boundary

Keep the existing Duplicate Finder repository and UI unchanged while this is evaluated. A dedicated Local Library catalog port and SQLite implementation should be a separate migration with compatibility tests for tags, sorting/undo, positive/negative filters and restart recovery. This issue's current implementation does not introduce a second index or silently change Local Library persistence semantics.