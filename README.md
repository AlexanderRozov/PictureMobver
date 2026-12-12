# PictureMobver

PictureMobver is a desktop app for browsing, previewing, sorting and downloading images.

It started with a simple job: go through a large folder of pictures without waiting for every file to load, decide what to keep, and move or copy images into the right folders. It has since grown a second side: a gallery browser for searching image boards and downloading posts. There is also an early, fully local retouch tool for removing text and watermarks by painting over them.

The project is built with **C#**, **.NET 10**, **Avalonia UI** and **SkiaSharp**. The code is split into Core, Application, Infrastructure and App projects so image handling, providers and UI do not all have to live in one place.

## What it can do today

### Browse and sort local folders

- Open a local folder and browse images in a dark desktop interface.
- Recursively scan folders in the background and stream results to the UI in batches. You do not have to wait for the entire folder to be scanned before the first images appear.
- Preview **PNG, JPG/JPEG, GIF and WebP** images.
- Move or copy selected images into user-configured destination folders.
- Use collision-safe file names so sorting does not silently overwrite an existing file.
- Navigate with Previous / Skip and undo the last sorting operation.
- Decode previews at a bounded size instead of loading every full-resolution original into the UI.
- Cache previews with a byte-limited LRU cache and prefetch nearby images.

GIF files can be opened, but the current preview shows a decoded frame; animated playback is not implemented yet.

### Search image galleries

The Gallery Browser is a separate part of the app. It does not replace or mix with the local-folder browser.

Current gallery providers:

- Danbooru
- Gelbooru
- e621
- yande.re
- Konachan
- Safebooru
- Rule34
- E-Hentai
- Wallhaven
- Pixiv
- Zerochan
- Pinterest (API and WebView capture)
- X / Twitter (WebView capture)
- Zerochan and Rule34 WebView capture tabs

The Gallery Browser includes:

- Search by tags, provider selection and page navigation.
- Tag suggestions where the provider supports them.
- Positive and negative tag filters. A negative term such as `-watermark` excludes matching posts; filtering is shared across providers, with provider-specific limitations where the source does not expose structured tags.
- A thumbnail grid and a post details panel with source, post ID, dimensions, format, file size and tags.
- A download-list review before adding posts to the download process. It separates new candidates from posts that are already queued and shows a per-source breakdown.
- A configurable starting page and maximum number of unique images to collect. Set the limit to `0` to collect all results available from the selected search.
- Provider-aware requests for thumbnails, previews and original files. HTML challenge pages and other non-image responses are detected instead of being treated as image data.
- Gelbooru JSON/XML API support with an HTML listing fallback. Counts obtained from HTML pagination are marked as approximate.
- Source-specific request limits. Temporary HTTP 429 responses and network/server errors can reduce concurrency and trigger a cooldown; successful requests gradually restore the limit.

Some providers do not expose the same metadata or search features. For example, when a source does not provide structured tags, a negative-tag fallback can only filter the information that is actually available to the app. Search totals may also be approximate when the site does not provide an exact count.

### Download gallery posts

Downloads are designed to be resumable and to avoid quietly accepting broken responses.

- The download queue is stored in SQLite and uses WAL mode.
- Queue items can recover after an interrupted application session.
- Downloads are written to a temporary `.part` file and moved to their final name only after the transfer completes.
- A sequential downloader processes one post at a time, retries failed attempts (five attempts by default), and moves on after the retry limit.
- Existing destination files are skipped, so running the same download again can continue a previous batch.
- Providers can report transfer progress.
- When a provider exposes a reduced-size sample instead of the original, the file name marks it with a `_sample` suffix.
- SHA-256 is used for duplicate checking across gallery sources and directory-based downloads.

The app deliberately keeps provider-specific URL resolution, API differences, HTTP behavior and media validation in Infrastructure rather than spreading that logic through the UI.

### Retouch text and watermarks

The Retouch tool is an early manual inpainting tool. It does **not** use a neural network or generative AI.

1. Open an image in Retouch.
2. Paint over the text, watermark or other small area you want to remove.
3. Undo the last stroke or clear the mask if needed.
4. Choose an inpainting method and radius.
5. Process the mask and inspect the result.
6. Save the result as a separate PNG copy.

Current implementation details:

- Local processing through OpenCvSharp / OpenCV.
- Brush-based mask painting.
- Telea and Navier–Stokes inpainting methods.
- Original image is not overwritten.
- The alpha channel is preserved for supported RGBA images.

Traditional inpainting reconstructs the selected area from nearby pixels. It works best for relatively small marks over simple or repetitive backgrounds; it cannot reliably recreate detailed artwork hidden underneath a large watermark.

## Project layout

The solution is split into four production projects and four test projects:

| Project | Responsibility |
| --- | --- |
| `PictureMobver.Core` | Domain models, provider contracts, image identity, sorting and retouch request models. |
| `PictureMobver.Application` | Use cases, provider registries, catalog paging and sequential gallery downloading. |
| `PictureMobver.Infrastructure` | File system access, gallery HTTP providers, SQLite queue, image decoding, caches and OpenCV retouch engine. |
| `PictureMobver.App` | Avalonia desktop UI, local browser, Gallery Browser and Retouch window. |
| `PictureMobver.Core.Tests` / `Application.Tests` / `Infrastructure.Tests` / `App.Tests` | Unit and integration tests for each layer. |

A few useful places to start:

- `src/PictureMobver.App/UI/MainWindow.axaml` — main application window.
- `src/PictureMobver.App/Features/Retouch/` — Retouch UI and canvas.
- `src/PictureMobver.Core/Abstractions/` — source and gallery provider contracts.
- `src/PictureMobver.Infrastructure/Sources/` — gallery provider implementations.
- `src/PictureMobver.Infrastructure/Downloads/` — persistent gallery download queue.
- `docs/Architecture.md` — dependency direction and performance rules.
- `docs/Architecture.md` — the current architecture reference, including UI ownership, download workflows, provider boundaries and performance rules.

## Architecture in a nutshell

The dependency direction is intentional:

```
Avalonia App (presentation)
          |
     Application
          |
        Core
          ^
   Infrastructure
```

- **Core** contains stable models and interfaces. It should not depend on Avalonia, SkiaSharp, HTTP or platform APIs.
- **Application** coordinates operations and chooses providers. It should not contain website-specific HTTP details.
- **Infrastructure** implements file access, image codecs, caches, persistence and remote gallery adapters.
- **App** is the presentation layer. It connects user actions to application services and displays their results.

When adding a new image source, implement the relevant provider interface and register it. Avoid putting provider-specific API logic in the UI or in Core.

## Performance approach

Large image collections are the main reason this app is structured the way it is.

The current implementation follows a few practical rules:

- Stream directory enumeration instead of waiting for a complete scan.
- Send results to the UI in batches.
- Keep image decoding off the UI thread.
- Limit concurrent preview decodes.
- Decode previews close to the size actually displayed.
- Use a byte-budgeted cache instead of keeping every decoded image in memory.
- Prefetch only nearby images.
- Cancel work that is no longer relevant after the user changes selection.
- Keep gallery request limits separate per source, and back off when a provider starts rejecting requests.
- Persist large download queues instead of rewriting a large JSON file for every state change.

Large-collection work now uses a virtualized gallery grid, bounded thumbnail workers, viewport-aware scheduling, batched Local Library enumeration and bounded metadata hydration. The remaining architecture work is tracked in `docs/Architecture.md`: Gallery search lifecycle ownership and the remaining Local Library/Shell dependency boundaries are still being migrated.

## Build and run

Requirements:

- .NET 10 SDK.
- For IDE development, **Visual Studio 2026 (18.0 or newer)** with the **.NET desktop development** workload.
- A target platform's native toolchain when publishing with Native AOT.

Visual Studio 2022 does not officially support targeting `net10.0`. A successful CLI build with the .NET 10 SDK does not make an older Visual Studio/MSBuild version compatible with the target framework. See [Microsoft's .NET and Visual Studio compatibility notes](https://learn.microsoft.com/en-us/dotnet/core/install/windows#net-versions-and-visual-studio).

Restore, build, run and test:

```sh
dotnet restore PictureMobver.sln
dotnet build PictureMobver.sln -c Release
dotnet run --project src/PictureMobver.App
dotnet test PictureMobver.sln -c Release
```

### Runtime assets and platform selection

The app project supports filtering NuGet runtime assets in **both Debug and Release** configurations. This controls which platform-specific files are copied to the build output's `runtimes` directory. It does not make platform-specific native dependencies portable: choose a RID that matches the machine where the app will run.

The setting is controlled with MSBuild properties:

| Property | Values | Meaning |
| --- | --- | --- |
| `PictureMobverRuntimeMode` | `All` | Default. Keep the current behavior and allow all runtime assets selected by package restore. |
| `PictureMobverRuntimeMode` | `CurrentPlatform` | Select the RID detected by the installed .NET SDK on the build machine. |
| `PictureMobverRuntimeMode` | `Custom` | Select one explicitly specified RID using `PictureMobverRuntimeIdentifier`. |

The mode is not tied to the build configuration, so the same options work with `-c Debug` and `-c Release`. Release currently enables Native AOT; Debug does not.

Examples (PowerShell or a shell with the same `dotnet` syntax):

```sh
# Default: preserve all runtime assets (Debug or Release)
dotnet build src/PictureMobver.App -c Debug
dotnet build src/PictureMobver.App -c Release

# Keep only runtime assets for the current build machine
dotnet build src/PictureMobver.App -c Debug -p:PictureMobverRuntimeMode=CurrentPlatform
dotnet build src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=CurrentPlatform

# Explicit target: Windows x64
dotnet build src/PictureMobver.App -c Debug -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=win-x64
dotnet build src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=win-x64
```

Common RIDs you can use with `Custom`:

| Platform | RID |
| --- | --- |
| Windows x64 | `win-x64` |
| Windows ARM64 | `win-arm64` |
| Linux x64 | `linux-x64` |
| Linux ARM64 | `linux-arm64` |
| macOS Intel | `osx-x64` |
| macOS Apple Silicon | `osx-arm64` |

To add another platform, pass its .NET RID as `PictureMobverRuntimeIdentifier`. The list above is a set of common examples, not an exhaustive list. Check the [.NET RID catalog](https://learn.microsoft.com/en-us/dotnet/core/rid-catalog) for other supported targets.

Publish one target RID per command. For example:

```sh
dotnet publish src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=win-x64
dotnet publish src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=linux-x64
dotnet publish src/PictureMobver.App -c Release -p:PictureMobverRuntimeMode=Custom -p:PictureMobverRuntimeIdentifier=osx-arm64
```

Use `osx-x64` for Intel Macs. Native AOT publishing must be performed with the appropriate toolchain for the target OS. Native dependency availability can differ by platform; check the runtime assets of native libraries before treating every feature as portable to every target.

When switching RIDs, use separate publish output directories or clean the previous output to avoid mixing files from different targets. A single `RuntimeIdentifier` represents one target platform; build/publish each target separately rather than passing a semicolon-separated RID list to this setting.

## Tests

The solution contains unit tests for sorting, tag filtering, page buffering, local source discovery, preview decoding, caching, sequential downloading, HTTP transfer behavior, atomic file writes, failure classification and queue duplicate/sample handling.

The real-network Danbooru integration tests are opt-in so ordinary test runs can stay deterministic. They require outbound HTTPS access to Danbooru and its media CDN.

PowerShell:

```powershell
$env:PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS = "1"
dotnet test tests/PictureMobver.Infrastructure.Tests/PictureMobver.Infrastructure.Tests.csproj --filter "FullyQualifiedName~DanbooruLiveIntegrationTests"
```

Bash:

```bash
PICTUREMOBVER_RUN_LIVE_GALLERY_TESTS=1 dotnet test tests/PictureMobver.Infrastructure.Tests/PictureMobver.Infrastructure.Tests.csproj --filter "FullyQualifiedName~DanbooruLiveIntegrationTests"
```

Without the environment variable, the live tests are skipped.

## Product roadmap

The product will be developed **C#-first**. C# is the only implementation target for the roadmap below. The Rust edition is temporarily out of active development: do not port roadmap features or synchronize implementation changes to Rust while the C# work is in progress. Once the C# milestones are implemented, tested and accepted, prepare a deliberate Rust port based on the verified C# behavior and shared acceptance scenarios.

The roadmap is ordered by product risk and user value. Reliability and preservation of existing working behavior take priority over adding new features. Each milestone must be completed and verified before moving to the next one.

### Working rules

- Make changes on the active C# feature branch, not directly on `main`. Keep `main` stable unless a separate merge is explicitly requested.
- Prefer small, reviewable changes. Avoid broad rewrites and avoid changing unrelated working providers or workflows.
- Keep the existing three-lane download system. Do not increase concurrency as a substitute for fixing throughput or reliability.
- Large collections and long-running gallery downloads are first-class scenarios, not edge cases.
- Do not silently skip, overwrite or mark a failed image as successfully saved. Surface failures and preserve enough state to resume.
- Keep original media bytes separate from decoded/resized preview data. Preview scaling must never change the saved original.
- Add automated tests for bug fixes and regression-prone provider behavior. Record manual test scenarios for cases that cannot be reliably covered by unit tests.

### Milestone 1 — Reliability and data integrity

**Goal:** every selected image is either saved correctly or reported as a durable, actionable failure. This milestone is C#-only.

Work in this order:

1. **Deterministic test harness.** Add an offline HTTP stub/loopback harness for large bodies, slow reads, interrupted streams, 404/410, HTML challenges, 429 + Retry-After, 5xx/509, ignored Range, invalid Content-Range, cancellation and local write failures. Keep live provider tests opt-in.
2. **Separate fetch, save and display.** Fetch original bytes to a unique temporary file, validate them, atomically save them, and only then attempt a bounded preview decode. A decoder failure must never discard a valid download. Replace mutable viewer-field save identity with an immutable `LoadedMedia` carrying source/post/media index, candidate, path, byte length, SHA-256 and extension.
3. **Unify failure classification and retry policy.** Use one `DownloadFailureClassifier` with `Transient`, `RateLimited`, `Missing`, `Rejected` and `LocalIo`. Honor Retry-After. Do not retry permanent failures or reduce network concurrency for disk/path errors.
4. **Persist per-item outcomes.** Use SQLite as the common outcome journal for queue, Download all and Sequential: success/original, reduced/sample, failed and unavailable. Record the candidate and attempts so every skipped item has an explanation.
5. **Verify integrity.** Store `content_sha256`, `byte_length` and `verified_at_utc`; validate image signatures and expected length before finalization. Use atomic same-volume replacement and never overwrite a valid destination with a partial file.
6. **Harden E-Hentai separately.** Verify sample/original behavior, 509 pages and alternate-server recovery with fixtures. Replace quadratic existing-file/cache checks and per-image manifest rewrites; synchronize shared page state and test galleries with thousands of images.

Architecture constraints for this milestone:

- Keep Core independent of UI, HTTP, SQLite and codecs.
- Put orchestration and retry policy in Application; Infrastructure implements HTTP, file and database ports.
- App windows must not own transfer policy, persistence or finalization. App may wire Infrastructure in its composition root.
- Replace provider capability `is` chains over time with one provider-neutral media plan (ordered candidates containing URL, referer and original/reduced classification). Do not combine this with a risky all-at-once provider rewrite.
- Do not delete duplicate downloads automatically. Preserve both paths or record an explicit duplicate relation; cleanup is a separate confirmed quarantine/trash action.
- Do not touch Rust until the C# milestone is implemented, tested and accepted.

**Exit criteria:** the offline test matrix passes; Sequential saves valid bytes even when display decoding fails; each item has an immutable identity and durable outcome; retries are category-aware; originals are never replaced by partial or reduced files; E-Hentai behavior is covered by saved fixtures.

### Milestone 2 — Large-collection performance

**Goal:** browsing remains responsive and memory/disk usage stays bounded with very large libraries and searches.

- Replace the remaining non-virtualized thumbnail-grid behavior with a virtualized grid that creates visual elements only for visible and nearby items.
- Introduce a bounded producer/consumer pipeline for enumeration, metadata extraction, thumbnail decoding and UI delivery. Every queue and cache must have explicit limits and cancellation.
- Keep file enumeration and gallery result collection independent from thumbnail visibility and thumbnail download completion.
- Use a byte-budgeted LRU thumbnail cache, deduplicate in-flight work and cancel stale requests when the selection or query changes.
- Batch metadata and database operations; avoid excessive small disk writes and repeated full-queue serialization.
- Keep full-resolution originals out of the thumbnail cache. Reuse already downloaded local files for previews and full-size viewing when the destination file is valid.
- For very large gallery searches (over 10,000 results), avoid fetching thumbnails when they are not needed or when doing so would materially slow down collection and downloading.
- Profile the Rust-reported disk/CPU pressure as a future porting concern, but implement and measure the C# pipeline first.
- Add repeatable benchmarks for startup, folder scanning, first visible thumbnails, scrolling, memory use, disk I/O and search/download throughput.

**Exit criteria:** the UI stays responsive on large collections; memory, queued work and cache sizes remain bounded; performance is measured against repeatable datasets rather than guessed.

### Milestone 3 — Local image library

**Goal:** make PictureMobver useful as a manager for a persistent local image collection, not only as a downloader.

- Support indexing and browsing multiple user-selected roots without requiring the user to open one folder at a time.
- Store searchable metadata in a persistent index: path, dimensions, format, file size, timestamps, hashes and available image metadata.
- Add filtering and sorting by metadata, tags and file properties.
- Reuse the same bounded thumbnail pipeline as the gallery browser.
- Detect moved or missing files and provide a controlled rescan/update workflow.
- Keep indexing explicit and cancellable; do not introduce an always-on FileSystemWatcher-based scan or automatic duplicate-finder start.

**Exit criteria:** users can search and browse a large local collection across configured roots without repeatedly rescanning and decoding every file.

### Milestone 4 — Duplicate detection and batch tools

**Goal:** provide safe tools for cleaning and processing local collections.

- Keep duplicate detection manually started by the user.
- Level 1: exact duplicate detection using SHA-256.
- Level 2: visual similarity using pHash/dHash, with thresholds initially configurable/testable around pHash 8 and dHash 10.
- For animated GIF and WebP, use SHA-256-only duplicate detection initially; do not compare a single decoded frame as if it represented the whole animation.
- Account for EXIF orientation when comparing visual content.
- Show duplicate groups and previews before any destructive action. Require confirmation before delete/move operations.
- Extend the compressor for files larger than 10 MB using Skia-based processing, with explicit extension include/exclude controls and duplicate highlighting.
- Preserve originals by default and make output destinations and overwrite behavior clear.

**Exit criteria:** duplicate and compression operations are repeatable, cancellable and non-destructive unless the user explicitly confirms an action.

### Milestone 5 — Image viewing, metadata and editing

**Goal:** make image inspection consistent across formats and preserve source fidelity.

- Add actual animated playback for GIF and animated WebP, with pause/play and frame/timing correctness.
- Keep Original save mode byte-preserving for animated formats. Conversion must be an explicit user choice.
- Improve EXIF orientation handling and metadata display.
- Establish consistent color-management behavior, including embedded ICC profiles where supported.
- Continue improving the local Retouch workflow: clear modes, reliable undo, predictable output and preservation of alpha where supported.
- Keep AI-based retouch/tagging out of scope until the deterministic local tools and core workflows are stable.

**Exit criteria:** supported formats display correctly, animation is not silently flattened in Original mode, and metadata/orientation/color behavior is covered by tests.

### Milestone 6 — Application structure and workflow UX

**Goal:** reduce UI orchestration complexity and make long-running work understandable.

- Gradually move remaining main-window orchestration into MVVM view models and Application use cases. Do this incrementally; do not rewrite the application in one pass.
- Keep provider-specific HTTP and parsing behavior in Infrastructure, domain rules in Core, and workflow coordination in Application.
- Organize the product around three clear workspaces: Online Gallery, Local Library and Tools.
- Provide a unified task center for active, paused, completed and failed operations, with meaningful progress and per-item/source status.
- Improve persistent settings, search history, saved filters and operation history.
- Add multi-step Undo where operations can be safely reversed; show clearly when an operation is not reversible.
- Keep the gallery's working three-lane downloader and its queue persistence, pause, retry and recovery behavior.
- Remove the duplicate Downloads tab/workflow when the task center provides the same capabilities; do not remove the underlying queue or downloader.
- Improve provider-specific authentication/settings and tag/search metadata only where the source actually supports them.
- Preserve the existing Stop Sequential control in the main gallery action area rather than placing it in the image viewer.

**Exit criteria:** the main window has less workflow logic, long-running operations are understandable and recoverable, and the user does not have to manage the same download through duplicate UI surfaces.

### Milestone 7 — Verification and release quality

**Goal:** make changes safe to ship and make regressions visible.

- Maintain unit and integration tests for Core, Application and Infrastructure.
- Add provider contract tests for pagination, URL resolution, media validation, rate limits and error classification.
- Keep live-site tests opt-in and separate from deterministic CI tests.
- Add stress scenarios for large folders, searches above 10,000 posts, long galleries, large originals, interrupted downloads and application restart/recovery.
- Track benchmark baselines and investigate regressions before release.
- Verify both build and tests for every milestone; document any manual checks that cannot be automated.
- Update the README and release notes when behavior or supported formats change.

**Exit criteria:** each milestone has passing automated checks, documented manual scenarios and no known regression in previously working workflows.

### Deferred until the C# roadmap is accepted

The following are intentionally not part of the current implementation sequence:

- Rust feature port and C#/Rust synchronization. Start only after the corresponding C# milestone is complete and accepted.
- Cloud synchronization and account-based library services.
- AI auto-tagging, generative retouch and local model integration.
- A full application rewrite or premature expansion to many new providers.
- Increasing downloader concurrency beyond the existing three lanes without benchmark evidence.


## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the commit policy, branch workflow and completion checklist.

## License

See [LICENSE](LICENSE). Before redistributing builds, review the licenses of Avalonia, SkiaSharp, OpenCV and their native dependencies as well.
